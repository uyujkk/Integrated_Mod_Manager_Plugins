using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>The few lines of the converter's log that say something to its user, in short; all others are left out.</summary>
internal static partial class KeyLines
{
    private const int Longest = 160;

    /// <summary>Null when the line is not one of them.</summary>
    public static string? Pick(string line, Texts texts)
    {
        line = line.Trim();
        string? found = Find(line, texts);
        return string.IsNullOrWhiteSpace(found) ? null : found.Length > Longest ? found[..(Longest - 1)] + "…" : found;
    }

    private static string? Find(string line, Texts texts)
    {
        if (line.StartsWith("[PROGRESS] ", StringComparison.Ordinal)) return Json(line["[PROGRESS] ".Length..], root => root.TryGetProperty("name", out JsonElement name) ? name.GetString() : null);
        if (Character().Match(line) is { Success: true } character) return texts.LogCharacter(character.Groups[1].Value);
        if (Object().Match(line) is { Success: true } part)
        {
            string name = Component().Replace(part.Groups[1].Value, string.Empty).Trim('_');
            return texts.LogMesh(name.Length > 0 && name[0] != '.' ? name : part.Groups[1].Value, part.Groups[2].Value);
        }
        if (Exported().Match(line) is { Success: true } made) return texts.LogExported(made.Groups[1].Value, made.Groups[2].Value, made.Groups[3].Value);
        if (Unmapped().Match(line) is { Success: true } lost) return texts.LogUnmapped(lost.Groups[1].Value.Replace("'", string.Empty, StringComparison.Ordinal));
        if (Audit().Match(line) is { Success: true } audit) return texts.LogAudit(audit.Groups[1].Value, audit.Groups[2].Value, audit.Groups[3].Value);
        if (line.StartsWith("HEALTH ", StringComparison.Ordinal))
            return Json(line["HEALTH ".Length..], root => texts.LogHealth(root.GetProperty("meshes").GetInt32(), root.GetProperty("textures").GetInt32(), root.GetProperty("switches").GetInt32(),
                root.TryGetProperty("physics", out JsonElement physics) && physics.ValueKind == JsonValueKind.True));
        // Its export times are written in Chinese only.
        if (line.StartsWith("[EFF] ", StringComparison.Ordinal)) return texts.IsChinese ? line["[EFF] ".Length..] : null;
        return line.StartsWith("WARNING ", StringComparison.Ordinal) || line.StartsWith("ERROR ", StringComparison.Ordinal) || Failure().IsMatch(line) ? line : null;
    }

    private static string? Json(string text, Func<JsonElement, string?> read)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    [GeneratedRegex(@"^\[character\] auto-detected (\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex Character();

    [GeneratedRegex(@"^OBJECT (.+): (\d+) tris", RegexOptions.CultureInvariant)]
    private static partial Regex Object();

    [GeneratedRegex(@"^C\d+_Component\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Component();

    [GeneratedRegex(@"^EXPORT_RESULT \{'meshes': (\d+), 'materials': (\d+), 'textures': (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Exported();

    [GeneratedRegex(@"^SWITCHES_UNMAPPED \[(.+?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Unmapped();

    [GeneratedRegex(@"^\[audit\] bones_checked=(\d+) .*errors=(\d+) warnings=(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Audit();

    [GeneratedRegex(@"^[A-Za-z_.]*(Error|Exception): ", RegexOptions.CultureInvariant)]
    private static partial Regex Failure();
}
