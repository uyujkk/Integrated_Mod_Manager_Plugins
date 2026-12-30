using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

namespace EfmiToEff.Tests;

/// <summary>The plugin as the Mod manager calls it, with a stand-in for Endfield Studio's converter and its release.</summary>
public sealed partial class PluginTests : IDisposable
{
    private const string Model = "[TextureOverrideBody]\nhash = 12345678\ndrawindexed = 3, 0, 0\n";
    private const string Switches = "[KeySwap]\nkey = 1\ntype = cycle\n$sleeve = 0, 1\n";
    private readonly string _root = Directory.CreateTempSubdirectory("imm-plugin-test-").FullName;

    static PluginTests() => PackageDownload.Pause = TimeSpan.Zero;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // Answers as the converter does; what it makes of a Mod depends on the Mod's name.
    private const string Converter = """
        using System; using System.IO; using System.Linq; using System.Threading;
        static class Program {
            static int Main(string[] a) {
                Func<string, string> value = name => a[Array.IndexOf(a, name) + 1];
                string mod = value("--mod"), target = value("--out"), reports = value("--reports"), store = value("--data-root");
                Console.WriteLine("[PROGRESS] {\"stage\": \"pipeline\", \"name\": \"slotmap\", \"percent\": 40}");
                if (mod.Contains("Reading"))
                    foreach (string name in new[] { "scan", "index", "index", "index", "index", "index", "scan" }) Console.WriteLine("[PROGRESS] {\"stage\": \"index\", \"name\": \"" + name + "\", \"percent\": 50}");
                Directory.CreateDirectory(Path.Combine(store, "inputs")); File.WriteAllText(Path.Combine(store, "inputs", "source.bin"), new string('x', 3000000));
                Directory.CreateDirectory(Path.Combine(store, "dependencies", "blender")); File.WriteAllText(Path.Combine(store, "dependencies", "blender", "tool"), "kept");
                if (mod.Contains("Slow")) Thread.Sleep(60000);
                if (mod.Contains("Add-on")) { Console.Error.WriteLine("RuntimeError: no reconstructed EFMI objects"); return 1; }
                if (mod.Contains("Broken")) { Console.Error.WriteLine("RuntimeError: stand-in failure"); Console.Error.WriteLine("Blender quit"); return 1; }
                Directory.CreateDirectory(target); Directory.CreateDirectory(reports);
                File.WriteAllText(Path.Combine(target, "mod.ini"), "[Mod]\nformat=3\nid=" + Path.GetFileName(target) + "\n");
                File.WriteAllText(Path.Combine(target, ".eff-studio-export.json"), "{\"efmi_path\": \"" + mod.Replace("\\", "\\\\") + "\"}");
                if (mod.Contains("Cards")) File.WriteAllText(Path.Combine(target, "started.txt"), Environment.GetEnvironmentVariable("EFF_NATIVE_TOOLS_DIR") + "|" + System.Diagnostics.Process.GetCurrentProcess().PriorityClass);
                if (mod.Contains("Odd")) File.WriteAllText(Path.Combine(target, "body.effres"), "of another make");
                if (mod.Contains("Private")) {
                    var own = new System.Security.AccessControl.FileSecurity(); own.SetSecurityDescriptorSddlForm("D:P(A;;FA;;;OW)(A;;FA;;;SY)(A;;FA;;;BA)", System.Security.AccessControl.AccessControlSections.Access);
                    File.SetAccessControl(Path.Combine(target, "mod.ini"), own);
                }
                if (!mod.Contains("Silent")) File.WriteAllText(Path.Combine(reports, "x-conversion-report.json"),
                    mod.Contains("Lossy") ? "{\"switches\": [1], \"switches_unmapped\": [\"$sleeve\", \"$is_ui_menu\", \"$help\"], \"skipped_unmapped_components\": [1, 2]}" : mod.Contains("Plain") ? "{\"switches\": []}" : "{\"switches\": [1, 2]}");
                return 0;
            }
        }
        """;

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(55, "55 B")]
    [InlineData(4096, "4 KB")]
    [InlineData(1048576, "1 MB")]
    public async Task CleanupReportsTheSpaceActuallyFreed(int bytes, string expected)
    {
        if (bytes > 0)
        {
            string inputs = Directory.CreateDirectory(Path.Combine(_root, "data", "data", "inputs")).FullName;
            File.WriteAllBytes(Path.Combine(inputs, "sample"), new byte[bytes]);
        }
        Assert.Equal("清理完成，已释放 " + expected, Text(Assert.Single((await RunAsync("clean")).Lines)));
        Assert.Equal("清理完成，已释放 0 B", Text(Assert.Single((await RunAsync("clean")).Lines)));
    }

    private static string Compile(string folder) => Compile(Path.Combine(folder, "efmi2eff-cli.exe"), Converter);

    private static string Compile(string program, string code)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        string source = Path.ChangeExtension(program, ".cs");
        File.WriteAllText(source, code);
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        using Process process = Process.Start(new ProcessStartInfo(compiler, $"/nologo /out:\"{program}\" \"{source}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return program;
    }

    private sealed class Answers(Dictionary<string, byte[]> pages, bool wholeFiles, List<long>? sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!pages.TryGetValue(request.RequestUri!.ToString(), out byte[]? body)) throw new HttpRequestException("no connection");
            RangeItemHeaderValue? range = wholeFiles ? null : request.Headers.Range?.Ranges.Single();
            if (range is not null) body = body[(int)range.From!.Value..(int)(range.To!.Value + 1)];
            sent?.Add(body.Length);
            return Task.FromResult(new HttpResponseMessage(range is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = new ByteArrayContent(body) });
        }
    }

    private bool _wholeFiles;
    private readonly List<long> _sent = [];

    private async Task<(int Code, JsonElement[] Lines)> RunAsync(Dictionary<string, byte[]>? pages, CancellationToken stop, params string[] args)
    {
        var output = new StringWriter();
        int code = await Plugin.RunAsync([.. args, "--data", Path.Combine(_root, "data"), "--language", "zh-CN", "--blender", Path.Combine(_root, "Blender 5.2", "blender.exe")], output, () => new HttpClient(new Answers(pages ?? [], _wholeFiles, _sent)), stop);
        return (code, [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => JsonDocument.Parse(line).RootElement)]);
    }

    private Task<(int Code, JsonElement[] Lines)> RunAsync(params string[] args) => RunAsync(null, CancellationToken.None, args);

    private static string Text(JsonElement line, string name = "text") => line.GetProperty(name).GetString()!;

    private string Mod(string name, string ini)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "mods", name)).FullName;
        File.WriteAllText(Path.Combine(folder, "mod.ini"), ini);
        return folder;
    }

    private Task<(int Code, JsonElement[] Lines)> ConvertAsync(string mod, string studio)
        => RunAsync("run", "--mod", mod, "--game", _root, "--out", Path.Combine(_root, "out"), "--library", Path.Combine(_root, "library"), "--studio", studio);

    private const string StudioUrl = "https://github.com/Arborsm/Endfield-Studio/releases/download/v{0}/studio.zip", BlenderUrl = "https://download.blender.org/release/Blender5.2/blender.zip", EffUrl = "https://github.com/ssice-a/EFF/releases/download/v2.0.41/tools.zip";

    private static byte[] Package(params string[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string file in files)
            {
                using Stream entry = zip.CreateEntry(file, CompressionLevel.NoCompression).Open();
                // What nobody needs is large.
                if (!file.EndsWith('\\')) entry.Write(new byte[file.Contains("big", StringComparison.Ordinal) ? 200_000 : 20]);
            }
        return stream.ToArray();
    }

    // As tools.py writes it: each wanted entry is a part, and the directory at the end.
    private static object Describe(string version, string url, byte[] package, string[] without, params string[] keep)
    {
        var parts = new List<(int At, int End)>();
        using (var zip = new ZipArchive(new MemoryStream(package)))
        {
            var described = new ToolPackage(new(version), url, package.Length, long.MaxValue, without, keep, []);
            int directory = BitConverter.ToInt32(package, package.Length - 6), at = 0;
            int[] starts = [.. zip.Entries.Select(entry => at = Find(package, entry.FullName, at) - 30), directory];
            for (int index = 0; index < zip.Entries.Count; index++)
                if (described.Wants(zip.Entries[index].FullName.Replace('\\', '/'))) parts.Add((starts[index], starts[index + 1]));
            parts.Add((directory, package.Length));
        }
        return new { version, url, size = package.Length, unpacked = 1_000_000, without, keep, parts = parts.Select(part => new { at = part.At, bytes = part.End - part.At, sha256 = Convert.ToHexString(SHA256.HashData(package[part.At..part.End])) }) };

        static int Find(byte[] data, string name, int from) => from + data.AsSpan(from).IndexOf(System.Text.Encoding.UTF8.GetBytes(name));
    }

    private static Dictionary<string, byte[]> Pages(byte[] studio, string version = "1.8.0", string? url = null, int format = 1)
    {
        url ??= string.Format(StudioUrl, version);
        byte[] blender = Package("blender-5/blender.exe", "blender-5/big.pdb", "blender-5/5.2/python/lib/a.py"),
            eff = Package("EFF_Native_Tools/nativepack/texconv.exe", "EFF_Native_Tools/nativepack/big.exe", "EFF_Native_Tools/vendor/PIL/Image.py");
        return new()
        {
            [ToolList.Url] = JsonSerializer.SerializeToUtf8Bytes(new
            {
                format, studio = Describe(version, url, studio, ["Endfield-Studio.exe", "studio_backend-", "docs/"]), blender = Describe("5.2.5", BlenderUrl, blender, ["blender-5/big"]),
                eff = Describe("2.0.41", EffUrl, eff, [""], "EFF_Native_Tools/nativepack/texconv.exe", "EFF_Native_Tools/vendor/PIL/")
            }),
            [url] = studio, [BlenderUrl] = blender, [EffUrl] = eff
        };
    }

    private string[] Files(string kind)
        => Directory.Exists(Path.Combine(_root, "data", kind)) ? [.. Directory.EnumerateFiles(Path.Combine(_root, "data", kind), "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Path.Combine(_root, "data", kind), path)).Order(StringComparer.Ordinal)] : [];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheFirstTimeItAsksThenGetsOnlyWhatIsNeeded(bool wholeFiles)
    {
        _wholeFiles = wholeFiles;
        CancellationToken stop = CancellationToken.None;
        Dictionary<string, byte[]> pages = Pages(Package("efmi2eff-cli.exe", "studio/a.py", "LICENSE", "Endfield-Studio.exe", "studio_backend-big.exe", "docs/a.md"));
        JsonElement asked = Assert.Single((await RunAsync(pages, stop, "ask")).Lines);
        Assert.False(asked.GetProperty("ready").GetBoolean());
        Assert.Contains("Endfield Studio 1.8.0", Text(asked, "question"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "data")), "nothing is downloaded before the user's yes");

        _sent.Clear();
        (int code, JsonElement[] lines) = await RunAsync(pages, stop, "prepare");
        Assert.Equal((0, "done"), (code, Text(lines[^1], "result")));
        if (!wholeFiles) Assert.InRange(_sent.Sum(), 1, 20_000);
        Assert.Equal([@"v1.8.0\LICENSE", @"v1.8.0\efmi2eff-cli.exe", @"v1.8.0\studio\a.py"], Files("endfield-studio"));
        Assert.Equal([@"v5.2.5\5.2\python\lib\a.py", @"v5.2.5\blender.exe"], Files("blender"));
        Assert.Equal([@"v2.0.41\eff-native-tools.json", @"v2.0.41\native-tools.zip"], Files("eff-tools"));
        // The converter takes this as the package the manifest names.
        string tools = Path.Combine(_root, "data", "eff-tools", "v2.0.41");
        JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(tools, "eff-native-tools.json"))).RootElement;
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(tools, "native-tools.zip")))).ToLowerInvariant(), Text(manifest, "sha256"));
        using (ZipArchive packed = ZipFile.OpenRead(Path.Combine(tools, "native-tools.zip")))
            Assert.Equal(["EFF_Native_Tools/nativepack/texconv.exe", "EFF_Native_Tools/vendor/PIL/Image.py"], packed.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        // From then on it needs no network.
        Assert.True(Assert.Single((await RunAsync("ask")).Lines).GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task TheUsersOwnBlenderIsNotDownloadedAgain()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Blender 5.2", "5.2", "python"));
        File.WriteAllText(Path.Combine(_root, "Blender 5.2", "blender.exe"), "x");
        Assert.Equal(0, (await RunAsync(Pages(Package("efmi2eff-cli.exe")), CancellationToken.None, "prepare")).Code);
        Assert.Empty(Files("blender"));
        Assert.True(Assert.Single((await RunAsync("ask")).Lines).GetProperty("ready").GetBoolean());
    }

    // As the package of 1.7.1 is made, with entries for the folders too.
    [Fact]
    public async Task APackageWithBackslashesIsUnpackedTheSame()
    {
        Dictionary<string, byte[]> pages = Pages(Package("efmi2eff-cli.exe", @"studio\", @"studio\deps\a.py", @"docs\", @"docs\a.md", "Endfield-Studio.exe"));
        Assert.Equal(0, (await RunAsync(pages, CancellationToken.None, "prepare")).Code);
        Assert.Equal([@"v1.8.0\efmi2eff-cli.exe", @"v1.8.0\studio\deps\a.py"], Files("endfield-studio"));
    }

    [Fact]
    public async Task APackageThatIsNotTheListedOneIsNotUsed()
    {
        byte[] package = Package("efmi2eff-cli.exe"), other = [.. package];
        other[40] ^= 1;
        Dictionary<string, byte[]> changed = Pages(package);
        changed[string.Format(StudioUrl, "1.8.0")] = other;
        // Another author's address, or a list for another plugin, is not followed; the list it was built with then names files this test does not have.
        foreach (Dictionary<string, byte[]> pages in new[] { changed, Pages(package, url: "https://example.org/studio.zip"), Pages(package, format: 2), Pages(Package("readme.txt")) })
        {
            (int code, JsonElement[] lines) = await RunAsync(pages, CancellationToken.None, "prepare");
            Assert.Equal((1, "failed"), (code, Text(lines[^1], "result")));
            Assert.Empty(Files("endfield-studio"));
            File.Delete(Path.Combine(_root, "data", "tools.json"));
        }
    }

    [Fact]
    public async Task ANewerVersionComesWithTheNextConversionAndAFailedUpdateChangesNothing()
    {
        byte[] program = File.ReadAllBytes(Compile(Path.Combine(_root, "studio")));
        byte[] Converter()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (Stream entry = zip.CreateEntry("efmi2eff-cli.exe").Open()) entry.Write(program);
            return stream.ToArray();
        }
        CancellationToken stop = CancellationToken.None;
        Assert.Equal(0, (await RunAsync(Pages(Converter()), stop, "prepare")).Code);
        string list = Path.Combine(_root, "data", "tools.json");
        Task<(int Code, JsonElement[] Lines)> Convert(Dictionary<string, byte[]> pages) => RunAsync(pages, stop, "run", "--mod", Mod("Coat", Model), "--game", _root, "--out", Path.Combine(_root, "out"));

        // The list is a day old, and what it names now cannot be had.
        File.SetLastWriteTimeUtc(list, DateTime.UtcNow.AddDays(-1));
        Dictionary<string, byte[]> newer = Pages(Converter(), "1.9.0"), gone = new(newer);
        gone.Remove(string.Format(StudioUrl, "1.9.0"));
        Assert.Equal(0, (await Convert(gone)).Code);
        Assert.Equal([@"v1.8.0\efmi2eff-cli.exe"], Files("endfield-studio"));

        string cache = Directory.CreateDirectory(Path.Combine(_root, "data", "data", "work", "cache")).FullName;
        (int code, JsonElement[] lines) = await Convert(newer);
        Assert.False(Directory.Exists(cache), "what the older version prepared is not used");
        Assert.Equal(0, code);
        Assert.Contains(lines, line => line.TryGetProperty("text", out JsonElement text) && text.GetString() == "正在更新 Endfield Studio");
        Assert.Equal([@"v1.9.0\efmi2eff-cli.exe"], Files("endfield-studio"));
    }

    [Fact]
    public void TheListItIsBuiltWithIsWhole()
    {
        ToolList list = ToolList.BuiltIn();
        Assert.True(list.Studio.Bytes < list.Studio.Size && list.Blender.Bytes < list.Blender.Size && list.Eff.Bytes < list.Eff.Size);
        Assert.True(list.Blender.Wants("blender-" + list.Blender.Version + "-windows-x64/blender.exe"));
    }

    [Fact]
    public void WhatCanBeChosenIsWhatTheConverterIsTold()
    {
        Assert.Equal(["--material-highlight-policy", "neutral", "--dissolve-transitions"], Options.Arguments(["run", "--option", "shine=neutral", "--option", "transitions=on"]));
        // Neither the plugin's own choice nor an unknown one says anything, and what comes after "--" is not ours.
        Assert.Empty(Options.Arguments(["run", "--option", "shine=auto", "--option", "shine=--install", "--", "--option", "colors=off"]));

        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "plugin.json"))) folder = Path.GetDirectoryName(folder)!;
        using JsonDocument about = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "plugin.json")));
        string[] offered = [.. about.RootElement.GetProperty("actions")[0].GetProperty("options").EnumerateArray()
            .SelectMany(option => option.GetProperty("choices").EnumerateArray().Skip(1).Select(choice => option.GetProperty("id").GetString() + "=" + choice.GetProperty("value").GetString()))];
        Assert.Equal(Options.Choices.Order(), offered.Order());

        Assert.Equal(["shapes=bake", "switches=off"], Options.Hints("Shape key of a toggle has no base"));
        Assert.Empty(Options.Hints("Not enough space on the disk"));
        Assert.Empty(Options.Arguments(["run", "--option", "physics=on"]));
        Assert.True(about.RootElement.GetProperty("actions")[0].GetProperty("options").EnumerateArray().Single(option => option.GetProperty("id").GetString() == "physics").GetProperty("unavailable").GetBoolean());
        Assert.Equal(["physics=off"], Options.Hints("command failed (1): 04_physics.log"));
    }

    // The converter keeps most files to their owner and administrators, and a manager without those rights could not read them.
    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task TheFilesOfANewModCanBeReadByWhoeverReadsItsFolder()
    {
        JsonElement answer = (await ConvertAsync(Mod("Coat Private", Model), Compile(Path.Combine(_root, "studio")))).Lines[^1];
        Assert.Equal("done", Text(answer, "result"));
        string ini = Path.Combine(Text(answer, "folder"), "mod.ini"), other = Path.Combine(_root, "other.txt");
        File.WriteAllText(other, string.Empty);
        static string[] Rules(string file) => [.. new FileInfo(file).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(rule => $"{rule.IdentityReference} {rule.FileSystemRights} {rule.IsInherited}").Order()];
        Assert.False(new FileInfo(ini).GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(Rules(other), Rules(ini));
        Assert.StartsWith("[Mod]", File.ReadAllText(ini));
    }

    // EFF refused what the converters before 1.8.2 made of the game's physics.
    [Theory]
    [InlineData("v1.8.0", "failed", "物理效果需要 Endfield Studio 1.8.2 或更高版本，当前为 1.8.0。请关闭此选项后重试。")]
    [InlineData("v1.8.2", "done", "转换完成")]
    [InlineData("v1.10.0", "done", "转换完成")]
    [InlineData("studio", "done", "转换完成")]
    public async Task PhysicsNeedsAConverterThatEffAccepts(string studio, string result, string text)
    {
        string mod = Mod("Coat", Model), program = Compile(Path.Combine(_root, studio));
        Task<(int Code, JsonElement[] Lines)> Run(string choice, params string[] more) => RunAsync(["run", "--option", "physics=" + choice, "--mod", mod, "--game", _root, "--out", Path.Combine(_root, "out"), "--studio", program, .. more]);
        // The option does nothing at present; only a trial asks for it.
        Assert.Equal("转换完成", Text((await Run("on")).Lines[^1]));
        JsonElement answer = (await Run("off", "--", "--physics", "inherit")).Lines[^1];
        Assert.Equal((result, text), (Text(answer, "result"), Text(answer)));
        Assert.Equal("转换完成", Text((await Run("off")).Lines[^1]));
    }

    [Theory]
    [InlineData("Coat", Switches, "done", "转换完成")]
    [InlineData("Coat Lossy", Switches, "partly", "转换完成，但缺少 1 个换装开关、2 个部件")]
    [InlineData("Coat Plain", Switches, "partly", "转换完成，但未保留换装开关")]
    [InlineData("Coat Plain", "", "done", "转换完成")]
    [InlineData("Coat Silent", "", "partly", "转换完成，但无法确认是否完整，请在使用前检查")]
    [InlineData("Coat Odd", Switches, "partly", "转换完成；文件中可能仍包含本机文件夹路径，分享前请注意")]
    [InlineData("Coat Odd Plain", Switches, "partly", "转换完成，但未保留换装开关；文件中可能仍包含本机文件夹路径，分享前请注意")]
    [InlineData("Coat Broken", "", "failed", "此 Mod 转换失败")]
    public async Task EachResultIsOnePlainSentence(string name, string switches, string result, string text)
    {
        string mod = Mod(name, Model + switches);
        (int code, JsonElement[] lines) = await ConvertAsync(mod, Compile(Path.Combine(_root, "studio")));
        Assert.Equal((result, text), (Text(lines[^1], "result"), Text(lines[^1])));
        JsonElement[] steps = lines[..^1];
        Assert.Equal((0, 1, 5, "分析 Mod 内容"), (steps[0].GetProperty("progress").GetInt32(), steps[0].GetProperty("step").GetInt32(), steps[0].GetProperty("steps").GetInt32(), Text(steps[0])));
        Assert.Contains(steps, line => Text(line) == "重建模型与骨骼绑定" && line.GetProperty("step").GetInt32() == 3);
        int[] shown = [.. steps.Select(line => line.GetProperty("progress").GetInt32())];
        Assert.Equal(shown.Order(), shown);
        Assert.Equal(result == "failed" ? 1 : 0, code);
        if (result == "failed")
        {
            Assert.Equal("stand-in failure", Text(lines[^1], "detail"));
            Assert.Contains("stand-in failure", Text(lines[^1], "output"), StringComparison.Ordinal);
        }
        else
        {
            Assert.True(File.Exists(Path.Combine(Text(lines[^1], "folder"), "mod.ini")));
            Assert.Equal($"{{\"efmi_path\": \"{name}\"}}", File.ReadAllText(Path.Combine(Text(lines[^1], "folder"), ".eff-studio-export.json")));
        }
        Assert.Equal(Model + switches, File.ReadAllText(Path.Combine(mod, "mod.ini")));
    }

    [Fact]
    public async Task ALineThatIsSaidAgainAndAgainIsInTheLogOnce()
    {
        JsonElement[] lines = (await ConvertAsync(Mod("Coat Reading", Model), Compile(Path.Combine(_root, "studio")))).Lines;
        string[] log = [.. lines.Where(line => line.TryGetProperty("log", out _)).Select(line => Text(line, "log"))];
        Assert.Equal(["slotmap", "scan", "index", "scan"], log);
    }

    [Fact]
    public async Task AModItCannotConvertIsSaidAtOnce()
    {
        string plain = Mod("Text only", "[Constants]\n"), modular = Mod("Modular", "[Constants]\n");
        foreach (string part in new[] { "Body", "Hat" }) Mod(Path.Combine("Modular", part), Model);
        Assert.Equal("无法转换：此 Mod 不包含 EFMI 模型", Text(Assert.Single((await ConvertAsync(plain, "none.exe")).Lines)));
        Assert.Equal("无法转换：暂不支持由多个模块组成的 Mod", Text(Assert.Single((await ConvertAsync(modular, "none.exe")).Lines)));
        Assert.Equal("Endfield Studio 安装失败", Text(Assert.Single((await RunAsync("run", "--mod", Mod("Coat", Model), "--game", _root, "--out", _root)).Lines)));
    }

    [Fact]
    public async Task AnAddOnWithoutItsMainPartSaysSo()
    {
        const string part = "namespace = Maker\\Hero\\Menu\\Hat\n" + Model + "if $\\Maker\\Hero\\Menu\\Core\\Active == 1\n$\\Library\\Glow = 1\n$\\Maker\\Hero\\Menu\\CoreMenu\\Open = 1\n$\\Maker\\Hero\\Menu\\CoreMenu\\Page = 1\nendif\n";
        string studio = Compile(Path.Combine(_root, "studio"));
        JsonElement alone = (await ConvertAsync(Mod("Add-on", part), studio)).Lines[^1];
        Assert.Equal(@"无法转换：此 Mod 是扩展包，缺少主体部分（Maker\Hero\Menu\Core）", Text(alone));
        Assert.Equal("no reconstructed EFMI objects", Text(alone, "detail"));
        Assert.Equal("无法转换：无法从此 Mod 中还原模型", Text((await ConvertAsync(Mod("Add-on 2", Model), studio)).Lines[^1]));
    }

    [Fact]
    public async Task SeveralModsInOneFolderAreConvertedOneByOne()
    {
        string studio = Compile(Path.Combine(_root, "studio")), folder = Path.Combine(_root, "mods", "Coats");
        Mod(Path.Combine("Coats", "Download", "Long Coat"), "namespace = Maker\\Coat\n" + Model + "run = CommandList\\Maker\\Coat\\Draw\n");
        Mod(Path.Combine("Coats", "Download", "Short Coat"), "namespace = Maker\\Coat\n" + Model);
        // A manager that takes one Mod only is told what to do.
        Assert.Equal("无法转换：此文件夹包含多个独立的 Mod（Long Coat、Short Coat）。请分别放入单独的文件夹后再转换", Text(Assert.Single((await ConvertAsync(folder, studio)).Lines)));

        (int code, JsonElement[] lines) = await RunAsync("run", "--mod", folder, "--game", _root, "--out", Path.Combine(_root, "out"), "--studio", studio, "--several");
        Assert.Equal((0, "done", "已转换 2 个 Mod，共 2 个"), (code, Text(lines[^1], "result"), Text(lines[^1])));
        JsonElement[] mods = [.. lines[^1].GetProperty("mods").EnumerateArray()];
        Assert.Equal(["Long Coat", "Short Coat"], mods.Select(mod => Text(mod, "name")));
        Assert.All(mods, mod => Assert.True(ModFolder.IsEffMod(Text(mod, "folder"))));
        Assert.Equal(Text(mods[0], "folder"), Text(lines[^1], "folder"));
        int[] shown = [.. lines[..^1].Select(line => line.GetProperty("progress").GetInt32())];
        Assert.Equal(shown.Order(), shown);
        Assert.Contains(lines, line => Text(line).StartsWith("(2/2) ", StringComparison.Ordinal) && line.GetProperty("progress").GetInt32() >= 50);

        Mod(Path.Combine("Coats", "Download", "Broken Coat"), Model);
        lines = (await RunAsync("run", "--mod", folder, "--game", _root, "--out", Path.Combine(_root, "out"), "--studio", studio, "--several")).Lines;
        Assert.Equal(("partly", "已转换 2 个 Mod，共 3 个；Broken Coat：此 Mod 转换失败"), (Text(lines[^1], "result"), Text(lines[^1])));
        Assert.Equal(4, Directory.GetDirectories(Path.Combine(_root, "out")).Length);
    }

    [Theory]
    [InlineData("namespace = Maker\\Menu\\Hat\n", "namespace = Maker\\Menu\\Coat\n", null)]
    [InlineData("namespace = Hat\n", "run = CommandList\\Hat\\Draw\n", null)]
    [InlineData("", "", "Menu.ini")]
    [InlineData("", "", "Core/menu.ini")]
    [InlineData("", "", "Hat/Second/mod.ini")]
    public void PartsOfOneModAreNotTakenForSeveral(string hat, string coat, string? more)
    {
        string folder = Path.Combine(_root, "mods", "Set");
        Mod(Path.Combine("Set", "Hat"), hat + Model);
        Mod(Path.Combine("Set", "Coat"), coat + Model);
        if (more is not null)
        {
            string file = Path.Combine(folder, more);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, more.EndsWith("mod.ini", StringComparison.Ordinal) ? Model : "[Constants]\n");
        }
        IReadOnlyList<string> models = ModFolder.FindModels(folder);
        Assert.Empty(ModParts.Separate(folder, models));
    }

    [Fact]
    public void AnIdInTheLibraryIsNotUsedAgain()
    {
        string library = Path.Combine(_root, "library");
        foreach (string id in new[] { "Coat", "Coat-2" })
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(library, "Hero", id)).FullName, "mod.ini"), $"[Mod]\nformat=3\nid={id}\n");
        Assert.Equal("Coat-3", ModFolder.FreeId("Coat", library));
        Assert.Equal("Red-Coat", ModFolder.FreeId("Red Coat!", library));
        Assert.Matches("^mod-[0-9a-f]{12}$", ModFolder.FreeId("外套", null));
    }

    [Fact]
    public async Task CancellingEndsTheConverter()
    {
        string studio = Compile(Path.Combine(_root, "studio"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        (int code, _) = await RunAsync(null, stop.Token, "run", "--mod", Mod("Slow", Model), "--game", _root, "--out", Path.Combine(_root, "out"), "--studio", studio);
        Assert.Equal(3, code);
        var watch = Stopwatch.StartNew();
        while (Process.GetProcessesByName("efmi2eff-cli").Any(process => { try { return process.MainModule?.FileName == studio; } catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; } }))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the converter still runs");
            await Task.Delay(100, CancellationToken.None);
        }
    }

    [Fact]
    public async Task CleaningFreesWhatItReadOfTheGameAndKeepsTheTools()
    {
        await ConvertAsync(Mod("Coat", Model), Compile(Path.Combine(_root, "studio")));
        string store = Path.Combine(_root, "data", "data");
        Assert.True(File.Exists(Path.Combine(store, "inputs", "source.bin")));
        Assert.Equal("清理完成，已释放 3 MB", Text(Assert.Single((await RunAsync("clean")).Lines)));
        Assert.False(Directory.Exists(Path.Combine(store, "inputs")));
        Assert.True(File.Exists(Path.Combine(store, "dependencies", "blender", "tool")));
    }

    [Fact]
    public void WhatItReadOfTheGameIsRemovedOnlyAboveTheLimit()
    {
        string store = Path.Combine(_root, "store"), read = Path.Combine(store, "inputs", "source.bin"), tool = Path.Combine(store, "dependencies", "blender", "tool");
        foreach (string file in new[] { read, tool }) Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(read, new string('x', 3000));
        File.WriteAllText(tool, new string('x', 9000));
        long usual = Studio.MostLeftovers;
        try
        {
            Studio.MostLeftovers = 3000;
            Studio.TrimLeftovers(store);
            Assert.True(File.Exists(read));
            Studio.MostLeftovers = 2999;
            Studio.TrimLeftovers(store);
            Assert.False(File.Exists(read));
            Assert.True(File.Exists(tool));
        }
        finally { Studio.MostLeftovers = usual; }
    }

    [Fact]
    public void TheProgressNeverGoesBackAndNeverStandsStillInALongStep()
    {
        double now = 0;
        var progress = new ConversionProgress(null, () => now);
        var shown = new List<int>();
        void Until(double time)
        {
            for (; now < time; now += 0.3) shown.Add(progress.Percent);
        }
        // As measured: what the converter said, and when.
        foreach ((double at, int percent) in new[] { (2.1, 12), (2.4, 22), (5.5, 24), (5.6, 34), (7.8, 48), (7.9, 56), (7.9, 66), (21.4, 86), (25.8, 93) })
        {
            Until(at);
            progress.Report("pipeline", percent);
        }
        Until(26);
        Assert.Equal(shown.Order(), shown);
        Assert.InRange(shown[^1], 90, 99);
        // The step in which its own number stood at 66 for 13 seconds.
        int[] export = [.. shown.Skip((int)(8 / 0.3)).Take((int)(13 / 0.3))];
        int longest = export.GroupBy(value => value).Max(group => group.Count());
        Assert.True(longest * 0.3 <= 2.5, $"stood still for {longest * 0.3:0.0} s");
        double[] took = progress.Finish()!;
        Assert.Equal(13.5, took[3], 0.5);
        Assert.Equal(took, new ConversionProgress(took, () => 0).Finish() ?? took);
    }

    [Fact]
    public void ReadingTheGameFirstTakesItsShareAndTheRestFollows()
    {
        double now = 0;
        var progress = new ConversionProgress([2, 3, 2, 10, 4], () => now);
        now = 1;
        progress.Report("index", 0);
        Assert.True(progress.ReadsTheGame);
        progress.Report("index", 100);
        Assert.Equal(70, progress.Percent);
        // Its own count begins again here.
        progress.Report("pipeline", 12);
        Assert.False(progress.ReadsTheGame);
        Assert.Equal(70, progress.Percent);
        progress.Report("pipeline", 66);
        now = 12;
        Assert.InRange(progress.Percent, 80, 99);
        Assert.Null(progress.Finish());
    }

    [Theory]
    [InlineData("[character] auto-detected zhuangfangyi (x)", "识别角色：zhuangfangyi")]
    [InlineData("OBJECT C0_Component0___Master_draw_horn: 942 tris, 600 verts", "模型 Master_draw_horn：942 个三角面")]
    [InlineData("OBJECT C4_Component4: 23323 tris, 14392 verts", "模型 C4_Component4：23323 个三角面")]
    [InlineData("OBJECT C4_Component4.001: 23560 tris, 13284 verts", "模型 C4_Component4.001：23560 个三角面")]
    [InlineData("EXPORT_RESULT {'meshes': 36, 'materials': 36, 'textures': 8, 'effects': 0, 'exportSeconds': 8.79}", "已导出 36 个模型、36 个材质、8 张贴图")]
    [InlineData("SWITCHES_UNMAPPED ['$is_ui_menu', '$b'] (components draw native geometry only)", "未匹配的开关：$is_ui_menu, $b")]
    [InlineData("SWITCHES_UNMAPPED []", null)]
    [InlineData("[audit] bones_checked=424 bone_mismatches=0 import=['FINISHED'] geom_objs=37 exp_dds=8 errors=0 warnings=0", "已检查 424 组骨骼：0 个错误，0 个警告")]
    [InlineData("HEALTH {\"meshes\":36,\"textures\":8,\"switches\":30}", "转换结果：36 个模型、8 张贴图、30 个开关")]
    [InlineData("HEALTH {\"meshes\":36,\"textures\":8,\"switches\":30,\"physics\":true}", "转换结果：36 个模型、8 张贴图、30 个开关，包含物理效果")]
    [InlineData("HEALTH {\"meshes\":36,\"textures\":8,\"switches\":30,\"physics\":false}", "转换结果：36 个模型、8 张贴图、30 个开关")]
    [InlineData("HEALTH nothing", null)]
    [InlineData("[PROGRESS] {\"stage\": \"pipeline\", \"name\": \"\\u6784\\u5efa\", \"percent\": 12}", "构建")]
    [InlineData("[PROGRESS] {\"stage\": \"index\", \"percent\": 12}", null)]
    [InlineData("ValueError: no mesh", "ValueError: no mesh")]
    [InlineData("EFMI-Tools.addon.exceptions", null)]
    [InlineData("[FAST-STAGE] export: 13.54s", null)]
    public void OnlyTheLinesThatSaySomethingAreShown(string line, string? shown) => Assert.Equal(shown, KeyLines.Pick(line, new Texts("zh-CN")));

    [Fact]
    public async Task TheStateNamesEachToolAndItsNewerVersion()
    {
        async Task<string[]> StateAsync(Dictionary<string, byte[]>? pages, params string[] more)
        {
            JsonElement answer = Assert.Single((await RunAsync(pages, CancellationToken.None, ["state", .. more])).Lines);
            Assert.Equal("done", Text(answer, "result"));
            return [.. answer.GetProperty("modules").EnumerateArray().Select(module => Text(module, "name") + "|" + Text(module, "version") + "|" + (module.TryGetProperty("newest", out JsonElement newest) ? newest.GetString() : "-"))];
        }
        byte[] studio = Package("efmi2eff-cli.exe", "Endfield-Studio.exe");
        Assert.Equal(["Endfield Studio||1.8.0", "EFF Native Tools||2.0.41", "Blender||5.2.5"], await StateAsync(Pages(studio)));
        Assert.False(Directory.Exists(Path.Combine(_root, "data", "endfield-studio")));
        Assert.Equal(0, (await RunAsync(Pages(studio), CancellationToken.None, "prepare")).Code);
        Assert.Equal(["Endfield Studio|1.8.0|-", "EFF Native Tools|2.0.41|-", "Blender|5.2.5|-"], await StateAsync(Pages(studio)));
        // A list older than the one it was built with is not gone by, however new the file is.
        Assert.Equal("Endfield Studio|1.8.0|1.9.0", (await StateAsync(Pages(studio, "1.9.0")))[0]);
        // Else it looks once a day, and at once when it is told to.
        Assert.Equal("Endfield Studio|1.8.0|1.9.0", (await StateAsync(Pages(studio, "1.9.1")))[0]);
        Assert.Equal("Endfield Studio|1.8.0|1.9.1", (await StateAsync(Pages(studio, "1.9.1"), "--fresh"))[0]);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "data", "tools.json"), DateTime.UtcNow.AddDays(-1));
        Assert.Equal("Endfield Studio|1.8.0|1.9.2", (await StateAsync(Pages(studio, "1.9.2")))[0]);
        // Without a network the list from before counts, unless it is older than the one it was built with.
        Assert.Equal("Endfield Studio|1.8.0|1.9.2", (await StateAsync(null, "--fresh"))[0]);
        File.WriteAllBytes(Path.Combine(_root, "data", "tools.json"), Pages(studio)[ToolList.Url]);
        Assert.Equal("Endfield Studio|1.8.0|" + ToolList.BuiltIn().Studio.Version, (await StateAsync(null))[0]);
        // Without a network nothing older than what is there is called newer.
        Assert.DoesNotContain(await StateAsync(null), module => module.StartsWith("Endfield Studio|1.8.0|1.7", StringComparison.Ordinal));
    }
}
