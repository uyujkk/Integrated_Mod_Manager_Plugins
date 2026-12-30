using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>What the converter says it made of a Mod.</summary>
internal sealed partial record StudioReport(int Switches, int LostSwitches, int LostParts)
{
    /// <summary>Null when the text is no report.</summary>
    public static StudioReport? Parse(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            int Count(string name) => root.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : -1;
            return root.ValueKind == JsonValueKind.Object && Count("switches") is >= 0 and var switches ? new(switches, LostOf(root), Math.Max(0, Count("skipped_unmapped_components"))) : null;
        }
        catch (JsonException) { return null; }
    }

    // Whether the Mod's own menu or help is open is no outfit switch, and EFF has a panel of its own.
    private static int LostOf(JsonElement root)
        => root.TryGetProperty("switches_unmapped", out JsonElement lost) && lost.ValueKind == JsonValueKind.Array ? lost.EnumerateArray().Count(name => !MenuVariable().IsMatch(name.ToString())) : 0;

    [GeneratedRegex(@"menu|^\$help$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MenuVariable();
}

/// <summary>
/// Endfield Studio (github.com/Arborsm/Endfield-Studio, AGPL-3.0), which does the conversion, and what it needs: Blender and
/// EFF's shared tools. As agreed with its author it is downloaded from their own releases, never passed on, and only its
/// command-line converter is called, as a program of its own: its data folder is not touched, and what it makes goes to a
/// folder of ours.
/// </summary>
/// <param name="data">The plugin's folder.</param>
/// <param name="store">Where the converter keeps its tools and what it read of the game: ours, not that of an Endfield Studio the user has.</param>
internal sealed partial class Studio(string data, string store)
{
    private const string Program = "efmi2eff-cli.exe", BlenderProgram = "blender.exe", EffPackage = "native-tools.zip", EffManifest = "eff-native-tools.json";
    private const string ProgressMark = "[PROGRESS] ";

    /// <summary>The two small tools the converter gets by itself: AnimeStudio and the add-on for Blender.</summary>
    private const long OwnDownloads = 14_000_000;

    /// <summary>Where Blender puts itself, and where the converter looks; tests name another place.</summary>
    internal string UsersBlender { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation", "Blender 5.2", BlenderProgram);

    /// <summary>This program, to stand in texconv's place; tests name another one.</summary>
    internal string Self { get; init; } = Environment.ProcessPath!;

    /// <summary>The first converter whose physics EFF takes.</summary>
    public static readonly Version FirstWithPhysics = new(1, 8, 2);

    /// <summary>Each version is in a folder of its name; null for a copy that is somewhere else.</summary>
    public static Version? VersionOf(string program) => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(program))?.TrimStart('v'), out Version? version) ? version : null;

    /// <summary>The converter, once it has been downloaded.</summary>
    public string? Converter => Newest("endfield-studio", Program);

    private string? OwnBlender => Newest("blender", BlenderProgram);

    private string? EffTools => Newest("eff-tools", EffManifest);

    // The user's own, or the whole one an earlier version of this plugin let the converter download.
    private bool HasOtherBlender => File.Exists(Path.Combine(store, "dependencies", "blender", BlenderProgram)) || File.Exists(UsersBlender) && Directory.Exists(Path.Combine(Path.GetDirectoryName(UsersBlender)!, "5.2", "python"));

    /// <summary>Whether everything is there, in whatever version.</summary>
    public bool IsReady => Converter is not null && EffTools is not null && (OwnBlender is not null || HasOtherBlender);

    private string? Newest(string kind, string file)
    {
        string folder = Path.Combine(data, kind);
        return !Directory.Exists(folder) ? null : Directory.GetDirectories(folder, "v*")
            .Select(path => (File: Path.Combine(path, file), Version: Version.TryParse(Path.GetFileName(path)[1..], out Version? version) ? version : null))
            .Where(found => found.Version is not null && File.Exists(found.File)).OrderByDescending(found => found.Version).Select(found => found.File).FirstOrDefault();
    }

    private IEnumerable<(string Kind, ToolPackage Package)> Missing(ToolList list)
    {
        bool Has(string kind, ToolPackage package, string file) => File.Exists(Path.Combine(data, kind, "v" + package.Version, file));
        if (!Has("endfield-studio", list.Studio, Program)) yield return ("endfield-studio", list.Studio);
        if (!Has("eff-tools", list.Eff, EffManifest)) yield return ("eff-tools", list.Eff);
        if (OwnBlender is not null ? !Has("blender", list.Blender, BlenderProgram) : !HasOtherBlender) yield return ("blender", list.Blender);
    }

    /// <summary>Each program it works with: the version that is there, and the one there should be.</summary>
    public IEnumerable<(string Name, Version? Version, Version Newest, bool YourOwn)> Modules(ToolList list)
    {
        static Version? Of(string? file) => file is null ? null : Version.Parse(Path.GetFileName(Path.GetDirectoryName(file))![1..]);
        yield return ("Endfield Studio", Of(Converter), list.Studio.Version, false);
        yield return ("EFF Native Tools", Of(EffTools), list.Eff.Version, false);
        yield return ("Blender", Of(OwnBlender), list.Blender.Version, OwnBlender is null && HasOtherBlender);
    }

    /// <summary>What still has to come over the network; the converter's own two tools count the first time.</summary>
    public long MissingBytes(ToolList list) => Missing(list).Sum(item => item.Package.Bytes) + (Directory.Exists(Path.Combine(store, "dependencies", "animestudio")) ? 0 : OwnDownloads);

    public bool IsCurrent(ToolList list) => !Missing(list).Any();

    /// <summary>Gets what is missing. Each package is used only once it is whole; its older versions go then.</summary>
    public async Task InstallAsync(HttpClient client, ToolList list, Action<int> percent, CancellationToken stop)
    {
        (string Kind, ToolPackage Package)[] missing = [.. Missing(list)];
        long all = missing.Sum(item => item.Package.Bytes), before = 0;
        int shown = -1;
        foreach ((string kind, ToolPackage package) in missing)
        {
            string folder = Directory.CreateDirectory(Path.Combine(data, kind)).FullName, target = Path.Combine(folder, "v" + package.Version), fresh = Path.Combine(folder, "download-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                await PackageDownload.GetAsync(client, package, fresh, bytes =>
                {
                    if ((int)((before + bytes) * 100 / all) is var now && now != shown) percent(shown = now);
                }, stop);
                Settle(kind, package, fresh);
                // What an older version prepared of a character makes a newer one convert differently. It is made again in seconds.
                if (kind == "endfield-studio" && Path.Combine(store, "work", "cache") is var cache && Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.Move(fresh, target);
            }
            finally { if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true); }
            before += package.Bytes;
            foreach (string old in Directory.GetDirectories(folder).Where(path => !string.Equals(path, target, StringComparison.OrdinalIgnoreCase)))
            {
                try { Directory.Delete(old, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static void Settle(string kind, ToolPackage package, string folder)
    {
        if (kind == "blender")
        {
            // Everything lies in one folder named after the version, which would only make the paths longer.
            string inner = Directory.GetDirectories(folder).Single();
            foreach (string path in Directory.GetFileSystemEntries(inner)) Directory.Move(path, Path.Combine(folder, Path.GetFileName(path)));
            Directory.Delete(inner);
        }
        if (kind == "eff-tools")
        {
            // The converter takes these tools from a local package with a manifest beside it, made for use without a network.
            string packed = Path.Combine(folder, EffPackage), inner = Path.Combine(folder, "EFF_Native_Tools");
            ZipFile.CreateFromDirectory(inner, packed, CompressionLevel.Fastest, includeBaseDirectory: true);
            Directory.Delete(inner, recursive: true);
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            using (FileStream archive = File.OpenRead(packed))
            {
                writer.WriteStartObject();
                writer.WriteString("format", "EFF_SHARED_NATIVE_TOOLS/3");
                writer.WriteString("url", package.Url);
                writer.WriteNumber("bytes", archive.Length);
                writer.WriteString("sha256", Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant());
                writer.WriteString("framework", "v" + package.Version);
                writer.WriteEndObject();
            }
            File.WriteAllBytes(Path.Combine(folder, EffManifest), stream.ToArray());
        }
        string expected = Path.Combine(folder, kind switch { "blender" => BlenderProgram, "eff-tools" => EffManifest, _ => Program });
        if (!File.Exists(expected)) throw new InvalidDataException("The package has no " + Path.GetFileName(expected) + ".");
    }

    /// <summary>
    /// Converts one Mod into <paramref name="target"/>. Returns the converter's reason and its last lines when it made none,
    /// and its report when it wrote one. It asks nothing, and gets the tools it misses from where its author gets them.
    /// </summary>
    /// <param name="spare">Leaves the game's graphics card alone, and lets everything else on the computer go first.</param>
    public async Task<(string? Failure, string Output, StudioReport? Report)> ConvertAsync(string program, string model, string target, string game, string work, string language, IEnumerable<string> more, bool spare,
        Action<string, int?> step, Action<string> heard, CancellationToken stop)
    {
        string reports = Path.Combine(work, "reports");
        string[] arguments = ["--data-root", store, "--lang", language, "--mod", model, "--game", game, "--out", target, "--work", Path.Combine(work, "steps"), "--reports", reports, "--yes", "--non-interactive", "--audit",
            .. OwnBlender is { } blender ? new[] { "--blender", blender } : [], .. more];
        // Without the last one it would look for these tools in the folders of an Endfield Studio the user has.
        Dictionary<string, string> settings = EffTools is not { } manifest ? [] : new()
        {
            ["EFMI2EFF_NATIVE_TOOLS_MANIFEST"] = manifest, ["EFMI2EFF_NATIVE_TOOLS_ARCHIVE"] = Path.Combine(Path.GetDirectoryName(manifest)!, EffPackage), ["EFMI2EFF_LOCAL_TOOLS_ONLY"] = "1"
        };
        if (spare && EffTools is { } tools)
        {
            (string folder, string? adapter) = SpareGraphics.Prepare(Path.Combine(Path.GetDirectoryName(tools)!, EffPackage), Self);
            (settings["EFF_NATIVE_TOOLS_DIR"], settings[SpareGraphics.AdapterSetting]) = (folder, adapter ?? string.Empty);
        }
        var said = new Queue<string>();
        int code = await StartAsync(program, arguments, settings, spare, line =>
        {
            heard(line);
            if (ParseProgress(line) is { } progress) { step(progress.Stage, progress.Percent); return; }
            said.Enqueue(line);
            if (said.Count > 200) said.Dequeue();
        }, stop);
        if (code != 0 || !ModFolder.IsEffMod(target)) return (Reason(said) is { Length: > 0 } reason ? reason : "exit code " + code, Last(said), null);
        string? report = Directory.Exists(reports) ? Directory.EnumerateFiles(reports, "*-conversion-report.json").FirstOrDefault() : null;
        return (null, string.Empty, report is null ? null : StudioReport.Parse(await File.ReadAllTextAsync(report, stop)));
    }

    /// <summary>What the converter read out of the game, by far the most of what it keeps. It reads it again when it needs it.</summary>
    private static readonly string[] Leftovers = ["inputs", "work", "outputs", Path.Combine("dependencies", "animestudio-workspace", "index")];

    public static long LeftoverBytes(string store) => Leftovers.Select(name => new DirectoryInfo(Path.Combine(store, name))).Where(folder => folder.Exists)
        .Sum(folder => folder.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length));

    /// <summary>Above this it is removed by itself after a conversion; a character read again takes some seconds. Tests set less.</summary>
    internal static long MostLeftovers { get; set; } = 5L * 1024 * 1024 * 1024;

    /// <summary>The next conversion goes on without it, so a file that is in use or protected is no failure.</summary>
    public static void TrimLeftovers(string store)
    {
        try { if (LeftoverBytes(store) > MostLeftovers) RemoveLeftovers(store); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void RemoveLeftovers(string store)
    {
        foreach (string path in Leftovers.Select(name => Path.Combine(store, name)).Where(Directory.Exists)) Directory.Delete(path, recursive: true);
    }

    internal static (string Stage, int? Percent)? ParseProgress(string line)
    {
        if (!line.StartsWith(ProgressMark, StringComparison.Ordinal)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(line[ProgressMark.Length..]);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string stage = root.TryGetProperty("stage", out JsonElement name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : string.Empty;
            return (stage, root.TryGetProperty("percent", out JsonElement number) && number.ValueKind == JsonValueKind.Number && number.GetDouble() is >= 0 and <= 100 and var value ? (int)value : null);
        }
        catch (JsonException) { return null; }
    }

    // Enough to find out what went wrong, for whoever helps with it.
    private static string Last(IEnumerable<string> lines)
    {
        string text = string.Join('\n', lines.TakeLast(60));
        return text.Length > 8000 ? text[^8000..] : text;
    }

    /// <summary>The line that says why, not the stack or Blender's farewell after it.</summary>
    internal static string Reason(IEnumerable<string> lines)
    {
        string[] all = [.. lines.Select(line => line.Trim()).Where(line => line.Length > 0)];
        return all.LastOrDefault(line => ErrorLine().IsMatch(line)) is { } error ? ErrorLine().Replace(error, string.Empty)
            : all.LastOrDefault(line => line.StartsWith("ERROR ", StringComparison.Ordinal)) is { } known ? known["ERROR ".Length..]
            : all.LastOrDefault(line => !line.StartsWith("Blender ", StringComparison.Ordinal)) ?? string.Empty;
    }

    private static async Task<int> StartAsync(string program, IEnumerable<string> arguments, IReadOnlyDictionary<string, string> settings, bool yields, Action<string> line, CancellationToken stop)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(program)
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        foreach ((string name, string value) in settings) start.Environment[name] = value;
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The converter did not start.");
        process.StandardInput.Close();
        if (yields)
        {
            // Blender and texconv, started by it later, take this over.
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }
        var gate = new object();
        async Task ReadAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync(stop) is { } text)
                lock (gate) line(text);
        }
        try
        {
            await Task.WhenAll(ReadAsync(process.StandardOutput), ReadAsync(process.StandardError), process.WaitForExitAsync(stop));
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            // Blender and the asset exporter run below it.
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
            throw;
        }
    }

    [GeneratedRegex(@"^[A-Za-z_.]*(Error|Exception): ", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();
}
