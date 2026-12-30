using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace ImmPlugins.EfmiToEff;

/// <summary>A stretch of a package, and what its bytes must hash to.</summary>
internal sealed record PackagePart(long At, long Bytes, string Sha256);

/// <summary>One version of another author's package, and which parts of it a conversion needs.</summary>
internal sealed record ToolPackage(Version Version, string Url, long Size, long Unpacked, IReadOnlyList<string> Without, IReadOnlyList<string> Keep, IReadOnlyList<PackagePart> Parts)
{
    public long Bytes => Parts.Sum(part => part.Bytes);

    public bool Wants(string name)
        => !name.EndsWith('/') && (Keep.Any(item => name.StartsWith(item, StringComparison.OrdinalIgnoreCase)) || !Without.Any(item => name.StartsWith(item, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// tools.json: the versions this plugin works with. The newest list lies in the plugin's repository, so another version of
/// Endfield Studio needs no new plugin; the one it was built with is used while that cannot be reached.
/// </summary>
internal sealed record ToolList(ToolPackage Studio, ToolPackage Blender, ToolPackage Eff)
{
    internal const string Url = "https://raw.githubusercontent.com/uyujkk/Integrated_Mod_Manager_Plugins/main/efmi-to-eff/tools.json";
    internal const string StudioRoot = "https://github.com/Arborsm/Endfield-Studio/releases/download/", BlenderRoot = "https://download.blender.org/release/", EffRoot = "https://github.com/ssice-a/EFF/releases/download/";
    private const long MaxBytes = 1024L * 1024 * 1024;

    /// <summary>Another format is for another version of this plugin. A package must come from its author's own place.</summary>
    internal static ToolList Parse(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            if (root.GetProperty("format").GetInt32() != 1) throw new InvalidDataException("The list of tools is for another version of the plugin.");
            return new(Read(root.GetProperty("studio"), StudioRoot), Read(root.GetProperty("blender"), BlenderRoot), Read(root.GetProperty("eff"), EffRoot));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new InvalidDataException("The list of tools cannot be read.", ex); }
    }

    private static ToolPackage Read(JsonElement item, string from)
    {
        string[] Names(string name) => [.. item.GetProperty(name).EnumerateArray().Select(value => value.GetString()!)];
        string url = item.GetProperty("url").GetString()!;
        long size = item.GetProperty("size").GetInt64(), end = 0;
        var parts = new List<PackagePart>();
        foreach (JsonElement part in item.GetProperty("parts").EnumerateArray())
        {
            var read = new PackagePart(part.GetProperty("at").GetInt64(), part.GetProperty("bytes").GetInt64(), part.GetProperty("sha256").GetString()!);
            if (read.At < end || read.Bytes <= 0 || read.Bytes > size - read.At || read.Sha256.Length != 64) throw new InvalidDataException("The list of tools names a wrong part.");
            end = read.At + read.Bytes;
            parts.Add(read);
        }
        if (!url.StartsWith(from, StringComparison.Ordinal) || url.Contains("..", StringComparison.Ordinal) || size is <= 0 or > MaxBytes || parts.Count is 0 or > 500)
            throw new InvalidDataException("The list of tools names a wrong package.");
        return new(Version.Parse(item.GetProperty("version").GetString()!), url, size, item.GetProperty("unpacked").GetInt64(), Names("without"), Names("keep"), parts);
    }

    internal static ToolList BuiltIn()
    {
        using Stream stream = typeof(ToolList).Assembly.GetManifestResourceStream("tools.json")!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// The newest list. It is asked for once a day, and at once when the user looks for updates (<paramref name="now"/>) or
    /// the one from before is older than the one this plugin was built with.
    /// </summary>
    public static async Task<ToolList> LoadAsync(HttpClient client, string folder, bool now, CancellationToken stop)
    {
        string kept = Path.Combine(folder, "tools.json");
        ToolList? Kept()
        {
            try { return File.Exists(kept) ? Parse(File.ReadAllText(kept)) : null; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
        }
        ToolList builtIn = BuiltIn();
        if (!now && File.Exists(kept) && DateTime.UtcNow - File.GetLastWriteTimeUtc(kept) is var age && age >= TimeSpan.Zero && age < TimeSpan.FromHours(20) && Kept() is { } recent && recent.Studio.Version >= builtIn.Studio.Version) return recent;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            string text = await client.GetStringAsync(Url, limit.Token);
            ToolList list = Parse(text);
            // The question before the first download leaves nothing on the disk.
            if (Directory.Exists(folder)) await File.WriteAllTextAsync(kept, text, stop);
            return list;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException || ex is OperationCanceledException && !stop.IsCancellationRequested)
        {
            return Kept() is { } before && before.Studio.Version >= builtIn.Studio.Version ? before : builtIn;
        }
    }
}

/// <summary>
/// Gets the needed parts of a package from its author's server. Each part is checked as it arrives, and one that fails is
/// fetched again alone.
/// </summary>
internal static class PackageDownload
{
    private const int Tries = 4;

    /// <summary>Before the first new try; the later ones wait longer. Tests do not wait.</summary>
    internal static TimeSpan Pause { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Unpacks what is wanted into a folder that does not exist yet.</summary>
    public static async Task GetAsync(HttpClient client, ToolPackage package, string target, Action<long> done, CancellationToken stop)
    {
        string file = target + ".download", fresh = target + ".new";
        try
        {
            // As large as the package, with holes where nothing was asked for: so it can be read as the archive it is.
            await using (FileStream to = File.Create(file))
            {
                to.SetLength(package.Size);
                long before = 0;
                foreach (PackagePart part in package.Parts)
                {
                    await PartAsync(client, package, part, to, bytes => done(before + bytes), stop);
                    before += part.Bytes;
                }
            }
            Unpack(file, package, fresh, stop);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(fresh, target);
        }
        finally
        {
            File.Delete(file);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true);
        }
    }

    private static async Task PartAsync(HttpClient client, ToolPackage package, PackagePart part, FileStream to, Action<long> done, CancellationToken stop)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
                request.Headers.Range = new(part.At, part.At + part.Bytes - 1);
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
                response.EnsureSuccessStatusCode();
                await using Stream from = await response.Content.ReadAsStreamAsync(stop);
                byte[] buffer = new byte[128 * 1024];
                // A proxy may send the whole file all the same.
                for (long skip = response.StatusCode == HttpStatusCode.PartialContent ? 0 : part.At; skip > 0;)
                {
                    int read = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(skip, buffer.Length)), stop);
                    if (read == 0) throw new InvalidDataException("The download ended too early.");
                    skip -= read;
                }
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                to.Position = part.At;
                long got = 0;
                while (got < part.Bytes)
                {
                    int read = await from.ReadAsync(buffer.AsMemory(0, (int)Math.Min(part.Bytes - got, buffer.Length)), stop);
                    if (read == 0) throw new InvalidDataException("The download ended too early.");
                    sha.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), stop);
                    done(got += read);
                }
                if (!string.Equals(Convert.ToHexString(sha.GetHashAndReset()), part.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded file is not the one the list names.");
                return;
            }
            catch (Exception ex) when (attempt < Tries && (ex is HttpRequestException or HttpIOException or InvalidDataException || ex is OperationCanceledException && !stop.IsCancellationRequested))
            {
                await Task.Delay(Pause * (attempt * attempt), stop);
            }
        }
    }

    internal static void Unpack(string file, ToolPackage package, string target, CancellationToken stop)
    {
        string root = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        long total = 0;
        using ZipArchive zip = ZipFile.OpenRead(file);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            // Some releases separate folders with a backslash, against the format's rules.
            string inside = entry.FullName.Replace('\\', '/');
            if (!package.Wants(inside)) continue;
            string path = Path.GetFullPath(Path.Combine(root, inside));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || inside.Contains(':')) throw new InvalidDataException("The package leaves its folder: " + entry.FullName);
            if ((total += entry.Length) > package.Unpacked) throw new InvalidDataException("The package is larger than the list says.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path);
        }
    }
}
