using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

internal sealed record StudioRelease(Version Version, string Url, long Size, string Sha256);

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
/// Endfield Studio (github.com/Arborsm/Endfield-Studio, AGPL-3.0), which does the conversion. As agreed with its author it is
/// downloaded from their own releases, never passed on, and only its command-line converter is called, as a program of its
/// own: its data folder is not touched, and what it makes goes to a folder of ours.
/// </summary>
internal sealed partial class Studio(string folder)
{
    private const string Program = "efmi2eff-cli.exe";
    private const string ProgressMark = "[PROGRESS] ";
    private const string ReleaseUrl = "https://api.github.com/repos/Arborsm/Endfield-Studio/releases/tags/v";
    private const string DownloadRoot = "https://github.com/Arborsm/Endfield-Studio/releases/download/";
    private const long MaxBytes = 1024L * 1024 * 1024;

    /// <summary>
    /// The one version this plugin is tried with. A newer one comes with an update of the plugin: its options, or the tools it
    /// asks for, may have changed.
    /// </summary>
    internal static readonly Version Tried = new(1, 7, 2);

    // Only the author's own window needs these: two thirds of the package.
    private static readonly string[] WindowOnly = ["Endfield-Studio.exe", "studio_backend-", "docs/"];

    /// <summary>The converter, once it has been downloaded.</summary>
    public string? Converter => Path.Combine(folder, "v" + Tried, Program) is var program && File.Exists(program) ? program : null;

    public static async Task<StudioRelease> ReleaseAsync(HttpClient client, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseUrl + Tried);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage response = await client.SendAsync(request, stop);
        response.EnsureSuccessStatusCode();
        return ParseRelease(await response.Content.ReadAsStringAsync(stop));
    }

    /// <summary>A GitHub release object. Only a package that lies in the author's releases and has a checksum counts.</summary>
    internal static StudioRelease ParseRelease(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        if (document.RootElement.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assets.EnumerateArray())
            {
                string Text(string name) => asset.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
                if (PackageName().Match(Text("name")) is { Success: true } name && Version.Parse(name.Groups["version"].Value) is var version && version == Tried && Text("browser_download_url") is var url && url.StartsWith(DownloadRoot, StringComparison.Ordinal)
                    && Digest().Match(Text("digest")) is { Success: true } digest && asset.TryGetProperty("size", out JsonElement size) && size.TryGetInt64(out long bytes) && bytes is > 0 and <= MaxBytes)
                    return new(version, url, bytes, digest.Groups["sha"].Value.ToLowerInvariant());
            }
        }
        throw new InvalidDataException("The release of Endfield Studio has no package.");
    }

    /// <summary>Downloads and unpacks a version. It is used only once it is whole and is the file the release names; older ones go then.</summary>
    public async Task InstallAsync(HttpClient client, StudioRelease release, Action<int> percent, Action unpacking, CancellationToken stop)
    {
        Directory.CreateDirectory(folder);
        string package = Path.Combine(folder, "download-" + Guid.NewGuid().ToString("N")), fresh = package + "-files", target = Path.Combine(folder, "v" + release.Version);
        try
        {
            using (HttpResponseMessage response = await client.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, stop))
            {
                response.EnsureSuccessStatusCode();
                await using Stream from = await response.Content.ReadAsStreamAsync(stop);
                await using FileStream to = File.Create(package);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[128 * 1024];
                long done = 0;
                int shown = -1;
                while (await from.ReadAsync(buffer, stop) is > 0 and var read)
                {
                    if ((done += read) > release.Size) throw new InvalidDataException("The downloaded file is larger than the release says.");
                    sha.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), stop);
                    if ((int)(done * 100 / release.Size) is var now && now != shown) percent(shown = now);
                }
                if (done != release.Size || !string.Equals(Convert.ToHexString(sha.GetHashAndReset()), release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded file is not the one the release names.");
            }
            unpacking();
            Unpack(package, fresh);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(fresh, target);
        }
        finally
        {
            File.Delete(package);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true);
        }
        foreach (string old in Directory.GetDirectories(folder, "v*").Where(path => !string.Equals(path, target, StringComparison.OrdinalIgnoreCase)))
        {
            try { Directory.Delete(old, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void Unpack(string package, string target)
    {
        string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        long total = 0;
        using (ZipArchive zip = ZipFile.OpenRead(package))
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                // Some releases separate folders with a backslash, against the format's rules.
                string inside = entry.FullName.Replace('\\', '/');
                if (inside.EndsWith('/') || WindowOnly.Any(name => inside.StartsWith(name, StringComparison.OrdinalIgnoreCase))) continue;
                string path = Path.GetFullPath(Path.Combine(root, inside));
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The package leaves its folder: " + entry.FullName);
                if ((total += entry.Length) > MaxBytes) throw new InvalidDataException("The package is too large.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path);
            }
        }
        if (!File.Exists(Path.Combine(root, Program))) throw new InvalidDataException("The package has no " + Program + ".");
    }

    /// <summary>
    /// Converts one Mod into <paramref name="target"/>. Returns the converter's reason when it made none, and its report
    /// when it wrote one. It asks nothing, and gets the tools it misses from where its author gets them.
    /// </summary>
    /// <param name="store">Where it keeps its tools and what it read of the game: ours, not that of an Endfield Studio the user has.</param>
    public static async Task<(string? Failure, StudioReport? Report)> ConvertAsync(string program, string model, string target, string game, string work, string store, string language, IEnumerable<string> more,
        Action<string, int?> step, CancellationToken stop)
    {
        string reports = Path.Combine(work, "reports");
        string[] arguments = ["--data-root", store, "--lang", language, "--mod", model, "--game", game, "--out", target, "--work", Path.Combine(work, "steps"), "--reports", reports, "--yes", "--non-interactive", "--audit", .. more];
        var said = new Queue<string>();
        int code = await StartAsync(program, arguments, line =>
        {
            if (ParseProgress(line) is { } progress) { step(progress.Stage, progress.Percent); return; }
            said.Enqueue(line);
            if (said.Count > 200) said.Dequeue();
        }, stop);
        if (code != 0 || !ModFolder.IsEffMod(target)) return (Reason(said) is { Length: > 0 } reason ? reason : "exit code " + code, null);
        string? report = Directory.Exists(reports) ? Directory.EnumerateFiles(reports, "*-conversion-report.json").FirstOrDefault() : null;
        return (null, report is null ? null : StudioReport.Parse(await File.ReadAllTextAsync(report, stop)));
    }

    /// <summary>What the converter read out of the game, by far the most of what it keeps. It reads it again when it needs it.</summary>
    private static readonly string[] Leftovers = ["inputs", "work", "outputs", Path.Combine("dependencies", "animestudio-workspace", "index")];

    public static long LeftoverBytes(string store) => Leftovers.Select(name => new DirectoryInfo(Path.Combine(store, name))).Where(folder => folder.Exists)
        .Sum(folder => folder.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length));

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

    /// <summary>The line that says why, not the stack or Blender's farewell after it.</summary>
    internal static string Reason(IEnumerable<string> lines)
    {
        string[] all = [.. lines.Select(line => line.Trim()).Where(line => line.Length > 0)];
        return all.LastOrDefault(line => ErrorLine().IsMatch(line)) is { } error ? ErrorLine().Replace(error, string.Empty)
            : all.LastOrDefault(line => line.StartsWith("ERROR ", StringComparison.Ordinal)) is { } known ? known["ERROR ".Length..]
            : all.LastOrDefault(line => !line.StartsWith("Blender ", StringComparison.Ordinal)) ?? string.Empty;
    }

    private static async Task<int> StartAsync(string program, IEnumerable<string> arguments, Action<string> line, CancellationToken stop)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(program)
        };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("The converter did not start.");
        process.StandardInput.Close();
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

    [GeneratedRegex(@"^Endfield-Studio-v(?<version>\d{1,5}\.\d{1,5}\.\d{1,5})-win64-tauri\.zip$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    [GeneratedRegex("^sha256:(?<sha>[0-9a-fA-F]{64})$", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    [GeneratedRegex(@"^[A-Za-z_.]*(Error|Exception): ", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();
}
