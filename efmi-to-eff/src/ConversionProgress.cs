using System.Globalization;
using System.Text.Json;

namespace ImmPlugins.EfmiToEff;

/// <summary>
/// One percentage for a whole conversion. The converter counts the reading of the game from 0 to 100 and then starts anew
/// at 12, and says nothing during its longest step. Here a step takes the share that it took the last time, moves on by
/// itself while it lasts, and the number never goes back.
/// </summary>
internal sealed class ConversionProgress
{
    public const int Steps = 5;

    // Seconds, measured with a Mod of 37 meshes; the last conversion on this PC replaces them.
    private static readonly double[] Usual = [2.5, 3.5, 2.5, 14, 5];
    private readonly double[] _expected, _took = new double[Steps];
    private readonly Func<double> _now;
    private double _from, _to, _since;
    private int _shown;

    /// <param name="now">The time in seconds.</param>
    public ConversionProgress(double[]? last, Func<double> now)
    {
        _expected = last is { Length: Steps } && last.All(time => double.IsFinite(time) && time is > 0 and < 3600) ? [.. last.Select(time => Math.Max(time, 0.5))] : Usual;
        (_now, _since) = (now, now());
        _to = Share(0);
    }

    /// <summary>The step that runs, from 0.</summary>
    public int Step { get; private set; }

    /// <summary>The game is being read, which only the first conversion of a version of the game does.</summary>
    public bool ReadsTheGame { get; private set; }

    /// <summary>What the converter said about where it is.</summary>
    public void Report(string stage, int? percent)
    {
        if (stage == "index")
        {
            // Minutes, against seconds for all the rest.
            if (!ReadsTheGame) (ReadsTheGame, _from, _to) = (true, Now(), 70);
            _shown = Math.Max(_shown, (int)(_from + (_to - _from) * (percent ?? 0) / 100));
            return;
        }
        int step = stage != "pipeline" || percent is not { } at ? Step : at switch { < 22 => 0, < 34 => 1, < 66 => 2, < 86 => 3, _ => 4 };
        if (step <= Step && !(ReadsTheGame && Step == 0)) return;
        double now = _now();
        if (!ReadsTheGame || Step > 0) _took[Step] += now - _since;
        double from = Now();
        double rest = _expected.Skip(step).Sum();
        (Step, _since, _from, _to) = (Math.Max(step, Step), now, from, from + (99 - from) * _expected[step] / rest);
        if (Step == 0) ReadsTheGame = false;
    }

    /// <summary>The percentage now.</summary>
    public int Percent => _shown = Math.Max(_shown, (int)Now());

    private double Share(int step) => 99 * _expected[step] / _expected.Sum();

    private double Now()
    {
        if (ReadsTheGame && Step == 0) return _shown;
        // Quick at first and slower the longer it takes, so it neither stands still nor runs ahead.
        double part = 0.97 * (1 - Math.Exp(-2 * (_now() - _since) / _expected[Math.Min(Step, Steps - 1)]));
        return Math.Max(_shown, _from + (_to - _from) * part);
    }

    /// <summary>How long each step took, for the next time; null when one was not seen.</summary>
    public double[]? Finish()
    {
        _took[Step] += _now() - _since;
        double[] took = [.. _took.Select((time, step) => time > 0 ? time : _expected[step])];
        return Step == Steps - 1 ? took : null;
    }

    public static double[]? Load(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            return [.. document.RootElement.EnumerateArray().Select(time => time.GetDouble())];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { return null; }
    }

    public static void Save(string path, double[] times)
    {
        try { File.WriteAllText(path, "[" + string.Join(", ", times.Select(time => time.ToString("0.##", CultureInfo.InvariantCulture))) + "]"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
