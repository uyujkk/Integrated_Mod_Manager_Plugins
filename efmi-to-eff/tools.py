"""Keeps tools.json, which tells the plugin what to download: which versions, and which parts of their packages.

    python tools.py make --studio 1.8.0 --blender 5.2.5 --eff 2.0.41 [--cache FOLDER]   write it anew
    python tools.py check --out FILE [--cache FOLDER]                                   the daily check, see below
    python tools.py settle --found FILE                                                 on GitHub: takes over what it found

A conversion needs only a part of each package, so the plugin asks the authors' servers for just these bytes. Every part
is named with its SHA-256; it was read here from a package whose own checksum is the one its author published.

The daily check looks for a newer Endfield Studio. It writes a tools.json that names it only when nothing the plugin relies
on has changed: what the converter is called with and answers, and the other tools it wants. There is no game on GitHub, so
no Mod is converted there. Otherwise it says what changed, and a person has to look.
"""
import argparse
import ast
import datetime
import hashlib
import io
import json
import os
import re
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
FILE = HERE / 'tools.json'
STUDIO, EFF = 'Arborsm/Endfield-Studio', 'ssice-a/EFF'
STUDIO_ASSET = 'Endfield-Studio-v{0}-win64-tauri.zip'
PROGRAM = 'efmi2eff-cli.exe'
GAP = 65536  # Closer parts are fetched in one request.
AGE = datetime.timedelta(hours=24)  # A release is often followed by its first fix on the same day.

# What a conversion does not need. "keep" wins over "without".
STUDIO_WITHOUT = ['Endfield-Studio.exe', 'studio_backend-', 'docs/']
BLENDER_WITHOUT = [
    'blender.pdb', 'blender-launcher.exe', 'blender_debug', 'blender_factory', 'blender_oculus', 'blender_startup', 'blender_system', 'BlendThumb', 'oculus.json', '5.2/datafiles/locale/', '5.2/datafiles/assets/', '5.2/datafiles/studiolights/',
    '5.2/datafiles/fonts/', '5.2/scripts/addons_core/', '5.2/scripts/templates', '5.2/scripts/freestyle/', 'blender.shared/usd/', 'blender.shared/materialx/',
    'blender.shared/OpenImageDenoise_device_', 'blender.shared/draco.dll', 'blender.shared/SDL3.dll', 'blender.shared/ur_loader.dll', 'blender.shared/ur_adapter_', 'blender.shared/MaterialXRenderGlsl.dll',
    'blender.shared/MaterialXGenMdl.dll', 'blender.shared/MaterialXGenOsl.dll', 'blender.shared/MaterialXRenderOsl.dll', 'blender.shared/meshoptimizer.dll',
    *('5.2/python/lib/' + name for name in ('test/', 'idlelib/', 'ensurepip/', 'tkinter/', 'turtledemo/')),
    *('5.2/python/lib/site-packages/' + name for name in ('pxr/', 'Cython', 'cython', 'pyximport/', 'pip', 'MaterialX', 'openvdb', 'setuptools', 'meson', 'docutils', 'PyOpenColorIO', 'OpenImageIO')),
]
BLENDER_KEEP = ['5.2/datafiles/fonts/Inter.woff2']
EFF_KEEP = ['EFF_Native_Tools/nativepack/' + name for name in ('eff_author_assets.dll', 'eff_author_core.dll', 'texconv.exe', 'THIRD_PARTY_NOTICES')] + ['EFF_Native_Tools/vendor/PIL/']


def fetch(url, accept='*/*'):
    headers = {'User-Agent': 'imm-plugins', 'Accept': accept}
    if url.startswith('https://api.github.com/') and os.environ.get('GITHUB_TOKEN'):
        headers['Authorization'] = 'Bearer ' + os.environ['GITHUB_TOKEN']
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=120) as response:
        return response.read()


def package(url, sha256, cache):
    """The whole package, checked against the checksum its author names."""
    path = Path(cache) / url.rsplit('/', 1)[1]
    if not path.is_file():
        path.write_bytes(fetch(url))
    if hashlib.sha256(path.read_bytes()).hexdigest() != sha256:
        raise ValueError(f'{path.name} is not the file its author names')
    return path


def wanted(name, entry):
    name = name.replace('\\', '/').lower()
    return not name.endswith('/') and (any(name.startswith(item.lower()) for item in entry['keep']) or not any(name.startswith(item.lower()) for item in entry['without']))


def describe(kind, version, url, path, without, keep=()):
    entry = {'version': version, 'url': url, 'size': path.stat().st_size, 'without': list(without), 'keep': list(keep), 'parts': []}
    data = path.read_bytes()
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        members = sorted(archive.infolist(), key=lambda item: item.header_offset)
        ends = [item.header_offset for item in members[1:]] + [archive.start_dir]
        spans = [(item.header_offset, end) for item, end in zip(members, ends) if wanted(item.filename, entry)] + [(archive.start_dir, len(data))]
        entry['unpacked'] = sum(item.file_size for item in members if wanted(item.filename, entry))
    merged = []
    for start, end in spans:
        if merged and start - merged[-1][1] <= GAP:
            merged[-1][1] = end
        else:
            merged.append([start, end])
    entry['parts'] = [{'at': start, 'bytes': end - start, 'sha256': hashlib.sha256(data[start:end]).hexdigest()} for start, end in merged]
    prove(data, entry)
    print(f"{kind} {version}: {sum(end - start for start, end in merged) / 1e6:.0f} of {len(data) / 1e6:.0f} MB in {len(merged)} parts")
    return entry


def prove(data, entry):
    """With nothing but the parts, everything that is wanted can be unpacked."""
    sparse = bytearray(len(data))
    for part in entry['parts']:
        sparse[part['at']:part['at'] + part['bytes']] = data[part['at']:part['at'] + part['bytes']]
    with zipfile.ZipFile(io.BytesIO(sparse)) as archive:
        for item in archive.infolist():
            if wanted(item.filename, entry):
                archive.read(item)


def start_blender(path, entry):
    """What is left of Blender must still start and have what the converter checks and uses."""
    with tempfile.TemporaryDirectory() as folder, zipfile.ZipFile(path) as archive:
        archive.extractall(folder, [item for item in archive.infolist() if wanted(item.filename, entry)])
        done = subprocess.run([next(Path(folder).glob('*/blender.exe')), '-b', '--factory-startup', '-noaudio', '--python-exit-code', '3', '--python-expr',
                               "import bpy, numpy, unicodedata; print('STARTED', bpy.app.version_string)"], capture_output=True, timeout=120)
    if done.returncode != 0 or b'STARTED' not in done.stdout:
        raise ValueError(f'What is left of Blender does not start: exit {done.returncode}')


def release(repository, tag):
    return json.loads(fetch(f'https://api.github.com/repos/{repository}/releases/{tag}', 'application/vnd.github+json'))


def asset(found, name):
    item = next((item for item in found['assets'] if item['name'] == name), None)
    if item is None or not str(item.get('digest', '')).startswith('sha256:'):
        raise ValueError(f'the release has no {name} with a checksum')
    return item['browser_download_url'], item['digest'][7:]


def studio_entry(found, version, cache):
    url, digest = asset(found, STUDIO_ASSET.format(version))
    path = package(url, digest, cache)
    return describe('Endfield Studio', version, url, path, STUDIO_WITHOUT), path


def constants(path):
    """The versions of its tools as Endfield Studio's own file names them; read, not run."""
    with zipfile.ZipFile(path) as archive:
        name = next(name for name in archive.namelist() if name.replace('\\', '/') == 'studio/deps/constants.py')
        tree = ast.parse(archive.read(name).decode('utf-8'))
    return {node.targets[0].id: node.value.value for node in tree.body if isinstance(node, ast.Assign) and isinstance(node.targets[0], ast.Name) and isinstance(node.value, ast.Constant)}


def make(args):
    studio, path = studio_entry(release(STUDIO, 'tags/v' + args.studio), args.studio, args.cache)
    named = constants(path)
    root = f'blender-{args.blender}-windows-x64/'
    url = f'https://download.blender.org/release/Blender{args.blender.rsplit(".", 1)[0]}/{root[:-1]}.zip'
    if named['BLENDER_VERSION'] != args.blender:
        raise ValueError('this Endfield Studio wants Blender ' + named['BLENDER_VERSION'])
    whole = package(url, named['BLENDER_SHA256'], args.cache)
    blender = describe('Blender', args.blender, url, whole, [root + item for item in BLENDER_WITHOUT], [root + item for item in BLENDER_KEEP])
    start_blender(whole, blender)
    url, digest = asset(release(EFF, 'tags/v' + args.eff), f'EFF_Shared_Native_Tools_v{args.eff}.zip')
    eff = describe("EFF's tools", args.eff, url, package(url, digest, args.cache), [''], EFF_KEEP)
    write(FILE, {'format': 1, 'skip': [], 'studio': studio, 'blender': blender, 'eff': eff})


def write(path, value):
    Path(path).write_text(json.dumps(value, ensure_ascii=False, indent=1) + '\n', encoding='utf-8', newline='\n')


def number(version):
    return tuple(int(part) for part in version.split('.'))


def changes(path, entry, known):
    """What is different for the plugin in this version; empty when nothing is."""
    found, named = [], constants(path)
    if named.get('BLENDER_VERSION') != known['blender']['version']:
        found.append(f"It wants Blender {named.get('BLENDER_VERSION')} instead of {known['blender']['version']}.")
    if number(str(named.get('EFF_MIN_NATIVE_TOOLS_VERSION', '0')).lstrip('v')) > number(known['eff']['version']):
        found.append(f"It wants EFF's tools {named.get('EFF_MIN_NATIVE_TOOLS_VERSION')} instead of {known['eff']['version']}.")
    with tempfile.TemporaryDirectory() as folder, zipfile.ZipFile(path) as archive:
        root = Path(folder) / 'studio'
        source = ''
        for item in archive.infolist():
            name = item.filename.replace('\\', '/')
            if not wanted(name, entry):
                continue
            target = (root / name).resolve()
            if root.resolve() not in target.parents:
                return [f'Its package leaves its folder: {name}']
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(archive.read(item))
            if name.startswith('studio/') and name.endswith('.py'):
                source += target.read_text(encoding='utf-8', errors='replace')
        for word in ('[PROGRESS] ', 'switches_unmapped', 'skipped_unmapped_components', '-conversion-report.json', 'EFMI2EFF_NATIVE_TOOLS_ARCHIVE', 'EFMI2EFF_NATIVE_TOOLS_MANIFEST', 'EFMI2EFF_LOCAL_TOOLS_ONLY'):
            if word not in source:
                found.append(f'Its files no longer mention "{word}".')
        program = root / PROGRAM
        if not program.is_file():
            return found + [f'It has no {PROGRAM}.']
        if sys.platform != 'win32':
            return found + ['The converter can only be started on Windows.']
        clean = {name: value for name, value in os.environ.items() if 'TOKEN' not in name.upper()}

        def call(*arguments):
            done = subprocess.run([program, *map(str, arguments)], capture_output=True, stdin=subprocess.DEVNULL, timeout=180, env=clean, cwd=root)
            return done.returncode, (done.stdout + done.stderr).decode('utf-8', 'replace')

        code, text = call('--version')
        if code != 0 or entry['version'] not in text:
            found.append(f'The converter does not start: {text[-300:]}')
        # As the plugin calls it, but without a game: it must understand every argument and then stop on its own.
        mod, work = Path(folder) / 'mod', Path(folder) / 'work'
        mod.mkdir()
        (mod / 'mod.ini').write_text('[TextureOverrideBody]\nhash = 12345678\ndrawindexed = 3, 0, 0\n', encoding='utf-8')
        code, text = call('--data-root', work / 'data', '--lang', 'zh-CN', '--mod', mod, '--game', work / 'game', '--out', work / 'out', '--work', work / 'steps', '--reports', work / 'reports',
                          '--blender', work / 'blender.exe', '--yes', '--non-interactive', '--audit')
        print(f'without a game: exit {code}: {text[-400:]}')
        if code in (0, 2) or 'unrecognized arguments' in text or 'invalid choice' in text:
            found.append(f'It no longer takes the arguments the plugin gives it: {text[-300:]}')
    return found


def newest(known):
    limit = datetime.datetime.now(datetime.timezone.utc) - AGE
    found = [item for item in json.loads(fetch(f'https://api.github.com/repos/{STUDIO}/releases?per_page=20', 'application/vnd.github+json'))
             if not item['draft'] and not item['prerelease'] and re.fullmatch(r'v\d{1,5}\.\d{1,5}\.\d{1,5}', item['tag_name'])
             and item['tag_name'][1:] not in known['skip'] and datetime.datetime.fromisoformat(item['published_at'].replace('Z', '+00:00')) <= limit]
    return max(found, key=lambda item: number(item['tag_name'][1:]), default=None)


def check(args):
    """Writes {"version", "changes", "tools"} when there is a newer version, and nothing otherwise."""
    known = json.loads(FILE.read_text(encoding='utf-8'))
    found = release(STUDIO, 'tags/v' + args.version) if args.version else newest(known)
    if found is None or not args.version and number(found['tag_name'][1:]) <= number(known['studio']['version']):
        print('Nothing newer than', known['studio']['version'])
        return
    version, tools = found['tag_name'][1:], None
    try:
        entry, path = studio_entry(found, version, args.cache)
        different = changes(path, entry, known)
        if not different:
            tools = {**known, 'studio': entry}
    except (ValueError, KeyError, StopIteration, SyntaxError, zipfile.BadZipFile, subprocess.SubprocessError, OSError) as error:
        different = [f'It could not be checked: {type(error).__name__}: {error}']
    print(version, 'can be used' if tools else 'needs a look:\n' + '\n'.join(different))
    write(args.out, {'version': version, 'changes': different, 'tools': tools})


def settle(args):
    """Commits the new entry, or opens one issue for the version. The other file comes from where the new version ran, so it is not trusted."""
    found, known = json.loads(Path(args.found).read_text(encoding='utf-8')), json.loads(FILE.read_text(encoding='utf-8'))
    version = found['version']
    if not re.fullmatch(r'\d{1,5}\.\d{1,5}\.\d{1,5}', version):
        raise ValueError('no version')

    def call(*command):
        return subprocess.run(command, check=True, capture_output=True, text=True, cwd=HERE.parent).stdout

    if found['tools']:
        # Made again here from the author's release: the parts and their checksums are the ones of the published package.
        entry, _ = studio_entry(release(STUDIO, 'tags/v' + version), version, args.cache)
        if number(version) <= number(known['studio']['version']) or version in known['skip']:
            raise ValueError('not a newer version')
        write(FILE, {**known, 'studio': entry})
        call('git', 'config', 'user.name', 'github-actions[bot]')
        call('git', 'config', 'user.email', '41898282+github-actions[bot]@users.noreply.github.com')
        call('git', 'commit', '-m', f'Use Endfield Studio {version}\n\nNothing the plugin relies on has changed. No Mod was converted with it here.', '--', str(FILE))
        call('git', 'push')
        print('tools.json names', version)
        return
    title = f'Endfield Studio {version} needs a look'
    if any(item['title'] == title for item in json.loads(call('gh', 'issue', 'list', '--state', 'all', '--limit', '200', '--json', 'title'))):
        print('There is an issue already')
        return
    lines = '\n'.join('- ' + str(item).replace('`', "'").replace('@', '(at)')[:500] for item in found['changes'])
    call('gh', 'issue', 'create', '--title', title, '--body', f"The plugin stays with {known['studio']['version']}, because something it relies on has changed:\n\n{lines}\n\nConvert a few Mods with the new version, then run `tools.py make`.\n\n---\n\n"
         f"插件先留在 {known['studio']['version']}：新版 {version} 改动了插件依赖的地方（见上）。请先用新版转几个 Mod 看看，没问题再运行 `tools.py make`。")
    print('An issue was opened')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(required=True)
    one = commands.add_parser('make')
    for option in ('--studio', '--blender', '--eff'):
        one.add_argument(option, required=True)
    one.set_defaults(run=make)
    two = commands.add_parser('check')
    two.add_argument('--out', required=True)
    two.add_argument('--version', help='look at this version instead of the newest')
    two.set_defaults(run=check)
    three = commands.add_parser('settle')
    three.add_argument('--found', required=True)
    three.set_defaults(run=settle)
    for command in (one, two, three):
        command.add_argument('--cache', default=tempfile.gettempdir())
    chosen = parser.parse_args()
    chosen.run(chosen)
