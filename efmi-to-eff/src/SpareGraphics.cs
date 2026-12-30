using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>
/// Compressing textures without the card the game runs on. The converter calls Microsoft's texconv, which takes the first
/// graphics card and cannot be told otherwise. So it gets a copy of EFF's tools in which texconv.exe is this program: that
/// calls the real one with the integrated graphics, or with the processor alone where there is none.
/// </summary>
internal static partial class SpareGraphics
{
    internal const string Texconv = "texconv.exe", Original = "texconv-original.exe", AdapterSetting = "IMM_TEXCONV_ADAPTER";
    private const string Folder = "spare-graphics";

    /// <summary>The real texconv when this program stands in its place; null otherwise.</summary>
    public static string? CalledFor(string? program)
        => program is not null && string.Equals(Path.GetFileName(program), Texconv, StringComparison.OrdinalIgnoreCase)
            && Path.Combine(Path.GetDirectoryName(program)!, Original) is var original && File.Exists(original) ? original : null;

    /// <summary>Calls the real one. Should the integrated graphics fail, the processor does it; the game's card never does.</summary>
    public static int Call(string original, string[] args, string? adapter)
    {
        if (args.Any(argument => argument.TrimStart('-', '/') is "gpu" or "nogpu")) return Start(original, args);
        return !string.IsNullOrEmpty(adapter) && Start(original, ["-gpu", adapter, .. args]) == 0 ? 0 : Start(original, ["-nogpu", .. args]);
    }

    private static int Start(string program, IEnumerable<string> args)
    {
        // Its output goes where this program's does.
        using Process process = Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false }) ?? throw new InvalidOperationException("texconv did not start.");
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>The tools' folder for the converter, made of the package once, and texconv's number for the integrated graphics.</summary>
    public static (string Tools, string? Adapter) Prepare(string package, string self)
    {
        string root = Path.Combine(Path.GetDirectoryName(package)!, Folder), tools = Path.Combine(root, "EFF_Native_Tools"), native = Path.Combine(tools, "nativepack");
        if (!File.Exists(Path.Combine(native, Original)))
        {
            // Only a whole one gets the name.
            string fresh = root + ".new";
            if (Directory.Exists(fresh)) Directory.Delete(fresh, recursive: true);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            ZipFile.ExtractToDirectory(package, fresh);
            string unpacked = Path.Combine(fresh, "EFF_Native_Tools", "nativepack");
            File.Move(Path.Combine(unpacked, Texconv), Path.Combine(unpacked, Original));
            Directory.Move(fresh, root);
        }
        // This program, again after each of its updates.
        FileInfo mine = new(self), there = new(Path.Combine(native, Texconv));
        if (!there.Exists || there.Length != mine.Length || there.LastWriteTimeUtc != mine.LastWriteTimeUtc) mine.CopyTo(there.FullName, overwrite: true);
        return (tools, Integrated() is { } card ? NumberOf(card, Listed(Path.Combine(native, Original))) : null);
    }

    private static string Listed(string texconv)
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo(texconv, "--help") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            string text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return text;
        }
        // Without the list it is the processor's work; whether texconv runs at all, the conversion will show.
        catch (Win32Exception) { return string.Empty; }
    }

    /// <summary>texconv's help ends with the cards it can use, as "1: VID:8086, PID:7D67 - Intel(R) Graphics".</summary>
    internal static string? NumberOf((uint Vendor, uint Device) card, string listed)
        => AdapterLine().Matches(listed).FirstOrDefault(line => Convert.ToUInt32(line.Groups[2].Value, 16) == card.Vendor && Convert.ToUInt32(line.Groups[3].Value, 16) == card.Device)?.Groups[1].Value;

    /// <summary>
    /// Null when there is no integrated graphics, or nothing else: a game then runs on it. Of one maker's two cards, NVIDIA's
    /// are never integrated.
    /// </summary>
    internal static (uint Vendor, uint Device)? Pick((uint Vendor, uint Device)? thriftiest, (uint Vendor, uint Device)? fastest)
        => thriftiest is { Vendor: not (Nvidia or Microsoft) } card && fastest is { Vendor: not Microsoft } other && card != other ? card : null;

    private const uint Nvidia = 0x10DE, Microsoft = 0x1414;

    private static (uint Vendor, uint Device)? Integrated()
    {
        const int thriftiest = 1, fastest = 2;
        try { return Pick(First(thriftiest), First(fastest)); }
        // Before Windows 10 1803 nothing tells them apart.
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    // The first card in Windows' order: IDXGIFactory6::EnumAdapterByGpuPreference and IDXGIAdapter1::GetDesc1.
    private static unsafe (uint Vendor, uint Device)? First(int preference)
    {
        Guid factoryId = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), adapterId = new("29038f61-3839-4626-91fd-086879011a05");
        if (CreateDXGIFactory1(in factoryId, out nint factory) < 0) return null;
        try
        {
            nint adapter;
            if (((delegate* unmanaged[Stdcall]<nint, uint, int, Guid*, nint*, int>)(*(void***)factory)[29])(factory, 0, preference, &adapterId, &adapter) < 0) return null;
            try
            {
                // The name is 128 characters long; the maker and the model follow it.
                uint* about = stackalloc uint[128];
                return ((delegate* unmanaged[Stdcall]<nint, uint*, int>)(*(void***)adapter)[10])(adapter, about) < 0 ? null : (about[64], about[65]);
            }
            finally { Marshal.Release(adapter); }
        }
        finally { Marshal.Release(factory); }
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid id, out nint factory);

    [GeneratedRegex(@"^\s*(\d+): VID:([0-9A-Fa-f]{1,8}), PID:([0-9A-Fa-f]{1,8})", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AdapterLine();
}
