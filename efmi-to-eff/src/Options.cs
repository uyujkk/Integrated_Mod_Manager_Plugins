namespace ImmPlugins.EfmiToEff;

/// <summary>
/// What the manager chose for a conversion ("--option id=value", as plugin.json lists them) in the converter's own
/// arguments. A value that is not known is left out: the converter then does what it does by itself.
/// </summary>
internal static class Options
{
    private static readonly Dictionary<string, string[]> Known = new(StringComparer.Ordinal)
    {
        ["shine=original"] = ["--material-highlight-policy", "original"],
        ["shine=neutral"] = ["--material-highlight-policy", "neutral"],
        ["shine=fabric"] = ["--material-highlight-policy", "fabric"],
        ["transitions=on"] = ["--dissolve-transitions"],
        // Not available, also where an older manager still offers it: with chr_0030_zhuangfy the game hangs (EFF issue 40).
        // It was ["--physics", "inherit"].
        ["physics=on"] = [],
        // Nothing for the converter: see UsesSpareGraphics.
        ["spare-graphics=off"] = [],
        ["cutout=pixel"] = ["--cutout-mode", "pixel"],
        ["cutout=geometry"] = ["--cutout-mode", "geometry"],
        ["shapes=bake"] = ["--bake-shapes"],
        ["body=off"] = ["--no-body-base"],
        ["colors=off"] = ["--no-colors"],
        ["switches=off"] = ["--no-switches"]
    };

    public static IEnumerable<string> Arguments(string[] args)
        => args.TakeWhile(argument => argument != "--").Zip(args.Skip(1)).Where(pair => pair.First == "--option").SelectMany(pair => Known.GetValueOrDefault(pair.Second) ?? []);

    /// <summary>Whether the game's graphics card is left alone, as it is unless the user chose otherwise.</summary>
    public static bool UsesSpareGraphics(string[] args) => !args.TakeWhile(argument => argument != "--").Zip(args.Skip(1)).Contains(("--option", "spare-graphics=off"));

    // The word in the converter's reason, and the choice that leaves out what it stumbled over.
    private static readonly (string Word, string Choice)[] Causes =
    [
        ("physics", "physics=off"), ("dissolve", "transitions=off"), ("cutout", "cutout=geometry"), ("alpha", "cutout=geometry"), ("shape", "shapes=bake"), ("slider", "shapes=bake"),
        ("body base", "body=off"), ("color", "colors=off"), ("colour", "colors=off"), ("switch", "switches=off"), ("toggle", "switches=off"), ("variant", "switches=off")
    ];

    /// <summary>What may help after this failure, the likeliest first; empty when the reason points at none of the choices.</summary>
    public static IEnumerable<string> Hints(string failure)
        => Causes.Where(cause => failure.Contains(cause.Word, StringComparison.OrdinalIgnoreCase)).Select(cause => cause.Choice).Distinct();

    /// <summary>For the test that plugin.json and this list agree.</summary>
    internal static IReadOnlyCollection<string> Choices => Known.Keys;
}
