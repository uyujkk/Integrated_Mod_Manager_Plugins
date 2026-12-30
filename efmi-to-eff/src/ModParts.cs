using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>
/// How the ini files of a download belong together, told by the namespaces they declare and use: whether a part of the same
/// Mod is missing, and whether the folder holds several Mods that have nothing to do with each other.
/// </summary>
internal static partial class ModParts
{
    /// <summary>
    /// The part an add-on needs and does not bring, such as Author\Mod\Core beside its own Author\Mod\Hat; null when nothing
    /// of its own family is missing. Libraries of others are not counted: they are not what a model is made of.
    /// </summary>
    public static string? Missing(string folder)
    {
        var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = new List<string>();
        foreach ((_, string text) in ModFolder.AllInis(folder))
        {
            declared.UnionWith(Declared(text));
            used.AddRange(Used(text));
        }
        HashSet<string> families = Families(declared);
        return used.Where(name => families.Contains(Family(name)) && !declared.Contains(name))
            // The main part has the plainest name: Core, and not CoreMenu.
            .OrderBy(name => name.Length).ThenBy(name => name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>The folders of the Mods that each stand alone in this one; empty when the models are parts of one Mod.</summary>
    public static IReadOnlyList<string> Separate(string folder, IReadOnlyList<string> models)
    {
        if (models.Count < 2) return [];
        // A download is often one folder in another.
        string top = folder;
        string[] branches = Branches();
        while (branches.Length == 1 && branches[0] != ".")
        {
            top = Path.Combine(top, branches[0]);
            branches = Branches();
        }
        // One model in each, or it is a Mod in parts.
        if (branches.Length != models.Count || branches.Contains(".")) return [];

        var declared = branches.ToDictionary(branch => branch, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        var used = new List<(string Branch, string Name)>();
        foreach ((string path, string text) in ModFolder.AllInis(folder))
        {
            // An ini beside them holds them together, as a menu does.
            if (Branch(top, path) is not { } branch || !declared.TryGetValue(branch, out HashSet<string>? names)) return [];
            names.UnionWith(Declared(text));
            used.AddRange(Used(text).Select(name => (branch, name)));
        }
        bool together = used.Any(use => !declared[use.Branch].Contains(use.Name) && declared.Values.Any(names => names.Contains(use.Name)))
            // Parts of one family, such as Author\Mod\Hat and Author\Mod\Coat. Two versions of a Mod have the same names instead.
            || declared.Values.Any(one => declared.Values.Any(other => one != other && !one.Overlaps(other) && Families(one).Overlaps(Families(other))));
        return together ? [] : [.. branches.Select(branch => Path.Combine(top, branch))];

        string[] Branches() => [.. models.Select(model => Branch(top, model)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static HashSet<string> Families(IEnumerable<string> names) => names.Select(Family).Where(family => family.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Branch(string top, string path) => Path.GetRelativePath(top, path).Split(Path.DirectorySeparatorChar)[0];

    private static string Family(string name) => name.LastIndexOf('\\') is > 0 and var at ? name[..at] : string.Empty;

    private static IEnumerable<string> Declared(string text) => Declaration().Matches(text).Select(match => match.Groups[1].Value.Trim());

    // $\Author\Mod\Core\Active, CommandList\Author\Mod\Core\Draw: the last part is the variable's or the section's own name.
    private static IEnumerable<string> Used(string text) => Use().Matches(text).Select(match => match.Groups[1].Value);

    [GeneratedRegex(@"^\s*namespace\s*=\s*([^\r\n;]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"(?:\$|\b(?:CommandList|Resource|CustomShader|Key|Preset))\\(\w+(?:\\\w+)*)\\\w+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Use();
}
