using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>What has to be known of a Mod's folder before and after the conversion.</summary>
internal static partial class ModFolder
{
    private const long MaxIniBytes = 8 * 1024 * 1024;
    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions Here = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive };

    /// <summary>
    /// The folders whose own ini files draw a model. The converter wants the one with the Mod's main ini, while a download
    /// often has it further in; several of them are a Mod made of modules, which it cannot put together.
    /// </summary>
    public static IReadOnlyList<string> FindModels(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        if (DrawsModel(folder)) return [folder];
        return [.. Directory.EnumerateDirectories(folder, "*", Deep)
            .Where(path => !Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar).Any(IsDisabled) && DrawsModel(path)).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Gives the files of a new Mod the permissions of the folder they are in. The converter writes most of them so that only
    /// their owner and administrators can open them, and the owner is the administrators when the manager runs as one: started
    /// without that, neither the manager nor another program could read the Mod.
    /// </summary>
    public static void ShareAsItsFolder(string mod)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (string file in Directory.EnumerateFiles(mod, "*", Deep))
        {
            // No rules of its own, and those of the folder let in.
            var permissions = new FileSecurity();
            permissions.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            // The Mod is whole without this, for instance on a drive that knows no permissions.
            try { new FileInfo(file).SetAccessControl(permissions); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException) { }
        }
    }

    /// <summary>Whether keys switch anything in an EFMI Mod.</summary>
    public static bool HasSwitches(string folder) => Inis(folder).Any(text => SwitchKey().IsMatch(text));

    public static bool IsEffMod(string folder) => File.Exists(Path.Combine(folder, "mod.ini")) && ModId().IsMatch(File.ReadAllText(Path.Combine(folder, "mod.ini")));

    /// <summary>An id for the new Mod, made from its name. EFF tells Mods apart by it, so one that is in the library is not used again.</summary>
    public static string FreeId(string name, string? library)
    {
        string id = NotInId().Replace(name, "-").Trim('-');
        // A name without any such letter still needs an id that is always the same for it.
        if (id.Length < 3) id = "mod-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..12].ToLowerInvariant();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(library))
        {
            foreach (string file in Directory.EnumerateFiles(library, "mod.ini", Deep))
                if (Read(file) is { } text && ModId().Match(text) is { Success: true } match) taken.Add(match.Groups["id"].Value.Trim());
        }
        string free = id;
        for (int number = 2; taken.Contains(free); number++) free = $"{id}-{number}";
        return free;
    }

    private static bool IsDisabled(string name) => name.StartsWith("DISABLED", StringComparison.OrdinalIgnoreCase);

    /// <summary>Every ini file the loader would read, with its text.</summary>
    public static IEnumerable<(string Path, string Text)> AllInis(string folder)
        => Directory.EnumerateFiles(folder, "*.ini", Deep).Where(path => !Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar).Any(IsDisabled))
            .Select(path => (path, Read(path))).Where(ini => ini.Item2 is not null).Select(ini => (ini.path, ini.Item2!));

    private static bool DrawsModel(string folder) => Inis(folder).Any(text => OverrideSection().IsMatch(text) && DrawCall().IsMatch(text));

    private static IEnumerable<string> Inis(string folder)
        => Directory.EnumerateFiles(folder, "*.ini", Here).Where(path => !IsDisabled(Path.GetFileName(path))).Select(Read).OfType<string>();

    private static string? Read(string path)
    {
        try { return new FileInfo(path).Length > MaxIniBytes ? null : File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"[^A-Za-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotInId();

    [GeneratedRegex(@"^\s*id\s*=\s*(?<id>[^\r\n;]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ModId();

    [GeneratedRegex(@"^\s*type\s*=\s*(cycle|toggle)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex SwitchKey();

    [GeneratedRegex(@"^\s*\[TextureOverride", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex OverrideSection();

    [GeneratedRegex(@"^\s*drawindexed\w*\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex DrawCall();
}
