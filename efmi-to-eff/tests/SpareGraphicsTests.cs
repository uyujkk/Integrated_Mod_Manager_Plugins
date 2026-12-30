using System.IO.Compression;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

namespace EfmiToEff.Tests;

/// <summary>That the game's graphics card is left alone: which one is taken instead, and that texconv is told so.</summary>
public sealed partial class PluginTests
{
    // Writes down how it is called. "--help" names the cards as the real one does; with a file "broken" beside it the cards fail.
    private const string Texconv = """
        using System; using System.IO;
        static class Program {
            static int Main(string[] a) {
                string folder = AppDomain.CurrentDomain.BaseDirectory;
                if (a[0] == "--help") { Console.WriteLine("   <adapter>:\n      0: VID:10DE, PID:2C02 - NVIDIA GeForce RTX 5080\n      1: VID:8086, PID:7D67 - Intel(R) Graphics"); return 0; }
                File.AppendAllText(Path.Combine(folder, "calls.txt"), string.Join(" ", a) + "\n");
                return a[0] == "-gpu" && File.Exists(Path.Combine(folder, "broken")) ? 1 : 0;
            }
        }
        """;

    [Theory]
    [InlineData(0x8086, 0x7D67, 0x10DE, 0x2C02, true)] // Intel beside NVIDIA
    [InlineData(0x1002, 0x13C0, 0x1002, 0x7550, true)] // AMD's two kinds
    [InlineData(0x8086, 0x7D67, 0x8086, 0x7D67, false)] // The only one: the game runs on it
    [InlineData(0x10DE, 0x2206, 0x10DE, 0x2208, false)] // Two graphics cards
    [InlineData(0x1414, 0x008C, 0x10DE, 0x2C02, false)] // Windows' own, without a chip
    public void OnlyIntegratedGraphicsBesideAnotherCardAreTaken(int vendor, int device, int fastVendor, int fastDevice, bool taken)
        => Assert.Equal(taken ? ((uint)vendor, (uint)device) : null, SpareGraphics.Pick(((uint)vendor, (uint)device), ((uint)fastVendor, (uint)fastDevice)));

    [Fact]
    public void TexconvsNumberOfACardIsReadFromItsHelp()
    {
        const string listed = "      0: VID:10DE, PID:2C02 - NVIDIA GeForce RTX 5080\r\n      1: VID:8086, PID:7D67 - Intel(R) Graphics\r\n      2: VID:10DE, PID:2C02 - NVIDIA GeForce RTX 5080\r\n";
        Assert.Equal("1", SpareGraphics.NumberOf((0x8086, 0x7D67), listed));
        Assert.Null(SpareGraphics.NumberOf((0x1002, 0x13C0), listed));
    }

    [Fact]
    public void TexconvNeverGetsTheGamesCard()
    {
        string folder = Path.Combine(_root, "native"), original = Compile(Path.Combine(folder, SpareGraphics.Original), Texconv), calls = Path.Combine(folder, "calls.txt");
        string[] Called(params string?[] adapters)
        {
            File.Delete(calls);
            foreach (string? adapter in adapters) Assert.Equal(0, SpareGraphics.Call(original, ["-f", "BC7_UNORM", "a b.png"], adapter));
            return File.ReadAllLines(calls);
        }
        Assert.Equal(["-gpu 1 -f BC7_UNORM a b.png", "-nogpu -f BC7_UNORM a b.png", "-nogpu -f BC7_UNORM a b.png"], Called("1", null, string.Empty));
        // Where the integrated graphics cannot do it, the processor does.
        File.WriteAllText(Path.Combine(folder, "broken"), string.Empty);
        Assert.Equal(["-gpu 1 -f BC7_UNORM a b.png", "-nogpu -f BC7_UNORM a b.png"], Called("1"));

        // It stands in only under that name and beside the real one.
        Assert.Equal(original, SpareGraphics.CalledFor(Path.Combine(folder, "texconv.exe")));
        Assert.Null(SpareGraphics.CalledFor(Path.Combine(folder, "efmi-to-eff.exe")));
        Assert.Null(SpareGraphics.CalledFor(Path.Combine(_root, "texconv.exe")));
    }

    [Fact]
    public async Task TheGamesCardIsOnlyUsedWhenTheUserChoosesIt()
    {
        string studio = Compile(Path.Combine(_root, "studio")), tools = Directory.CreateDirectory(Path.Combine(_root, "data", "eff-tools", "v2.0.41")).FullName;
        string real = Compile(Path.Combine(_root, "package", "EFF_Native_Tools", "nativepack", "texconv.exe"), Texconv);
        ZipFile.CreateFromDirectory(Path.Combine(_root, "package"), Path.Combine(tools, "native-tools.zip"));
        File.WriteAllText(Path.Combine(tools, "eff-native-tools.json"), "{}");
        string mod = Mod("Cards", Model), native = Path.Combine(tools, "spare-graphics", "EFF_Native_Tools", "nativepack");
        async Task<string> StartedAsync(params string[] more)
        {
            (int code, JsonElement[] lines) = await RunAsync(["run", "--mod", mod, "--game", _root, "--out", Path.Combine(_root, "out"), "--studio", studio, .. more]);
            Assert.True(code == 0, lines[^1].ToString());
            return File.ReadAllText(Path.Combine(Text(lines[^1], "folder"), "started.txt"));
        }

        Assert.Equal("|" + System.Diagnostics.Process.GetCurrentProcess().PriorityClass, await StartedAsync("--option", "spare-graphics=off"));
        Assert.False(Directory.Exists(native));
        Assert.Equal(Path.Combine(tools, "spare-graphics", "EFF_Native_Tools") + "|BelowNormal", await StartedAsync());
        Assert.Equal(File.ReadAllBytes(real), File.ReadAllBytes(Path.Combine(native, SpareGraphics.Original)));
        Assert.Equal(new FileInfo(Environment.ProcessPath!).Length, new FileInfo(Path.Combine(native, SpareGraphics.Texconv)).Length);

        // Made once; only this program is put there again, after an update of it.
        File.WriteAllText(Path.Combine(native, "mark"), string.Empty);
        File.WriteAllText(Path.Combine(native, SpareGraphics.Texconv), "an older one");
        await StartedAsync("--option", "spare-graphics=on");
        Assert.True(File.Exists(Path.Combine(native, "mark")));
        Assert.Equal(new FileInfo(Environment.ProcessPath!).Length, new FileInfo(Path.Combine(native, SpareGraphics.Texconv)).Length);
    }
}
