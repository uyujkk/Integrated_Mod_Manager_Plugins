using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

namespace EfmiToEff.Tests;

/// <summary>The plugin as the Mod manager calls it, with a stand-in for Endfield Studio's converter and its release.</summary>
public sealed class PluginTests : IDisposable
{
    private const string Model = "[TextureOverrideBody]\nhash = 12345678\ndrawindexed = 3, 0, 0\n";
    private const string Switches = "[KeySwap]\nkey = 1\ntype = cycle\n$sleeve = 0, 1\n";
    private readonly string _root = Directory.CreateTempSubdirectory("imm-plugin-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // Answers as the converter does; what it makes of a Mod depends on the Mod's name.
    private const string Converter = """
        using System; using System.IO; using System.Linq; using System.Threading;
        static class Program {
            static int Main(string[] a) {
                Func<string, string> value = name => a[Array.IndexOf(a, name) + 1];
                string mod = value("--mod"), target = value("--out"), reports = value("--reports"), store = value("--data-root");
                Console.WriteLine("[PROGRESS] {\"stage\": \"pipeline\", \"name\": \"slotmap\", \"percent\": 40}");
                Directory.CreateDirectory(Path.Combine(store, "inputs")); File.WriteAllText(Path.Combine(store, "inputs", "source.bin"), new string('x', 3000000));
                Directory.CreateDirectory(Path.Combine(store, "dependencies", "blender")); File.WriteAllText(Path.Combine(store, "dependencies", "blender", "tool"), "kept");
                if (mod.Contains("Slow")) Thread.Sleep(60000);
                if (mod.Contains("Broken")) { Console.Error.WriteLine("RuntimeError: stand-in failure"); Console.Error.WriteLine("Blender quit"); return 1; }
                Directory.CreateDirectory(target); Directory.CreateDirectory(reports);
                File.WriteAllText(Path.Combine(target, "mod.ini"), "[Mod]\nformat=3\nid=" + Path.GetFileName(target) + "\n");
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
        Assert.Equal("清理好了，释放了 " + expected, Text(Assert.Single((await RunAsync("clean")).Lines)));
        Assert.Equal("清理好了，释放了 0 B", Text(Assert.Single((await RunAsync("clean")).Lines)));
    }

    private static string Compile(string folder)
    {
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "converter.cs"), program = Path.Combine(folder, "efmi2eff-cli.exe");
        File.WriteAllText(source, Converter);
        string compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
        using Process process = Process.Start(new ProcessStartInfo(compiler, $"/nologo /out:\"{program}\" \"{source}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return program;
    }

    private sealed class Answers(Dictionary<string, byte[]> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => pages.TryGetValue(request.RequestUri!.ToString(), out byte[]? body) ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) })
                : throw new HttpRequestException("no connection");
    }

    private async Task<(int Code, JsonElement[] Lines)> RunAsync(Dictionary<string, byte[]>? pages, CancellationToken stop, params string[] args)
    {
        var output = new StringWriter();
        int code = await Plugin.RunAsync([.. args, "--data", Path.Combine(_root, "data"), "--language", "zh-CN"], output, () => new HttpClient(new Answers(pages ?? [])), stop);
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

    private static Dictionary<string, byte[]> Release(byte[] package, byte[]? sent = null, string version = "1.7.2", string root = "https://github.com/Arborsm/Endfield-Studio/releases/download/")
    {
        string name = $"Endfield-Studio-v{version}-win64-tauri.zip", url = root + "v" + version + "/" + name;
        return new()
        {
            ["https://api.github.com/repos/Arborsm/Endfield-Studio/releases/tags/v1.7.2"] = JsonSerializer.SerializeToUtf8Bytes(new
            {
                assets = new[] { new { name, browser_download_url = url, size = (long)package.Length, digest = "sha256:" + Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant() } }
            }),
            [url] = sent ?? package
        };
    }

    private byte[] Package(params string[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string file in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open());
                if (!file.EndsWith('\\')) writer.Write("made up");
            }
        return stream.ToArray();
    }

    [Fact]
    public async Task TheFirstTimeItAsksThenGetsTheConverterWithoutItsWindow()
    {
        CancellationToken stop = CancellationToken.None;
        Dictionary<string, byte[]> pages = Release(Package("efmi2eff-cli.exe", "studio/a.py", "LICENSE", "Endfield-Studio.exe", "studio_backend-x86_64-pc-windows-msvc.exe", "docs/a.md"));
        JsonElement asked = Assert.Single((await RunAsync(pages, stop, "ask")).Lines);
        Assert.False(asked.GetProperty("ready").GetBoolean());
        Assert.Contains("Endfield Studio 1.7.2", Text(asked, "question"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "data")), "nothing is downloaded before the user's yes");

        (int code, JsonElement[] lines) = await RunAsync(pages, stop, "prepare");
        Assert.Equal((0, "done"), (code, Text(lines[^1], "result")));
        string folder = Path.Combine(_root, "data", "endfield-studio");
        Assert.Equal(["LICENSE", "efmi2eff-cli.exe", @"studio\a.py"], Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Path.Combine(folder, "v1.7.2"), path)).Order(StringComparer.Ordinal));
        // From then on it needs no network.
        Assert.True(Assert.Single((await RunAsync("ask")).Lines).GetProperty("ready").GetBoolean());
    }

    // As the package of 1.7.1 is made, with entries for the folders too.
    [Fact]
    public async Task APackageWithBackslashesIsUnpackedTheSame()
    {
        Dictionary<string, byte[]> pages = Release(Package("efmi2eff-cli.exe", @"studio\", @"studio\deps\a.py", @"docs\", @"docs\a.md", "Endfield-Studio.exe"));
        (int code, JsonElement[] lines) = await RunAsync(pages, CancellationToken.None, "prepare");
        Assert.Equal((0, "done"), (code, Text(lines[^1], "result")));
        string folder = Path.Combine(_root, "data", "endfield-studio", "v1.7.2");
        Assert.Equal(["efmi2eff-cli.exe", @"studio\deps\a.py"], Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(folder, path)).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(folder, "docs")));
    }

    [Fact]
    public async Task APackageThatIsNotTheReleasesIsNotUsed()
    {
        CancellationToken stop = CancellationToken.None;
        byte[] package = Package("efmi2eff-cli.exe"), other = [.. package];
        other[^1] ^= 1;
        foreach (Dictionary<string, byte[]> pages in new[] { Release(package, sent: other), Release(package, version: "1.8.0"), Release(package, root: "https://example.org/"), Release(Package("readme.txt")) })
        {
            (int code, JsonElement[] lines) = await RunAsync(pages, stop, "prepare");
            Assert.Equal((1, "failed"), (code, Text(lines[^1], "result")));
            string folder = Path.Combine(_root, "data", "endfield-studio");
            Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any());
        }
        Assert.Contains("GitHub", Text(Assert.Single((await RunAsync("ask")).Lines)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Coat", Switches, "done", "转好了")]
    [InlineData("Coat Lossy", Switches, "partly", "转好了，但少了 1 个换装开关、2 个部件")]
    [InlineData("Coat Plain", Switches, "partly", "转好了，但换装开关没有保留下来")]
    [InlineData("Coat Plain", "", "done", "转好了")]
    [InlineData("Coat Silent", "", "partly", "转好了，但没法确认有没有少东西，用之前先看一眼")]
    [InlineData("Coat Broken", "", "failed", "这个 Mod 没转成")]
    public async Task EachResultIsOnePlainSentence(string name, string switches, string result, string text)
    {
        string mod = Mod(name, Model + switches);
        (int code, JsonElement[] lines) = await ConvertAsync(mod, Compile(Path.Combine(_root, "studio")));
        Assert.Equal((result, text), (Text(lines[^1], "result"), Text(lines[^1])));
        Assert.Equal((40, "正在转换"), (lines[0].GetProperty("progress").GetInt32(), Text(lines[0])));
        Assert.Equal(result == "failed" ? 1 : 0, code);
        if (result == "failed") Assert.Equal("stand-in failure", Text(lines[^1], "detail"));
        else Assert.True(File.Exists(Path.Combine(Text(lines[^1], "folder"), "mod.ini")));
        Assert.Equal(Model + switches, File.ReadAllText(Path.Combine(mod, "mod.ini")));
    }

    [Fact]
    public async Task AModItCannotConvertIsSaidAtOnce()
    {
        string plain = Mod("Text only", "[Constants]\n"), modular = Mod("Modular", "[Constants]\n");
        foreach (string part in new[] { "Body", "Hat" }) Mod(Path.Combine("Modular", part), Model);
        Assert.Equal("这个 Mod 转不了：里面没有 EFMI 的模型", Text(Assert.Single((await ConvertAsync(plain, "none.exe")).Lines)));
        Assert.Equal("这个 Mod 转不了：它由好几个模块拼成，现在还不支持", Text(Assert.Single((await ConvertAsync(modular, "none.exe")).Lines)));
        Assert.Equal("Endfield Studio 没有装好", Text(Assert.Single((await RunAsync("run", "--mod", plain, "--game", _root, "--out", _root)).Lines)));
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
        Assert.Equal("清理好了，释放了 3 MB", Text(Assert.Single((await RunAsync("clean")).Lines)));
        Assert.False(Directory.Exists(Path.Combine(store, "inputs")));
        Assert.True(File.Exists(Path.Combine(store, "dependencies", "blender", "tool")));
    }
}
