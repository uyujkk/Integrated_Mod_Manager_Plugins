using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

Console.OutputEncoding = new UTF8Encoding(false);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) => (args.Cancel, _) = (true, stop.CancelAsync());
return await Plugin.RunAsync(args, Console.Out, () => new HttpClient { DefaultRequestHeaders = { { "User-Agent", "imm-plugin" } }, Timeout = TimeSpan.FromMinutes(60) }, stop.Token);

namespace ImmPlugins.EfmiToEff
{
    /// <summary>
    /// The plugin as the Mod manager calls it (see the repository's README): "ask" says whether something has to be
    /// downloaded first, "prepare" downloads it, "run" converts one Mod, "clean" frees what it left behind. Every line written is one JSON object.
    /// </summary>
    internal static class Plugin
    {
        public static async Task<int> RunAsync(string[] args, TextWriter output, Func<HttpClient> connect, CancellationToken stop)
        {
            string? Value(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
            var gate = new object();
            void Say(params (string Name, object? Value)[] values)
            {
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    writer.WriteStartObject();
                    foreach ((string name, object? value) in values)
                    {
                        if (value is string text) writer.WriteString(name, text);
                        else if (value is bool yes) writer.WriteBoolean(name, yes);
                        else if (value is int number) writer.WriteNumber(name, number);
                    }
                    writer.WriteEndObject();
                }
                lock (gate)
                {
                    output.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
                    output.Flush();
                }
            }

            if (args.Length == 0 || Value("--data") is not { } data)
            {
                Say(("result", "failed"), ("text", "Usage: efmi-to-eff ask|prepare|run|clean --data FOLDER [--language zh-CN] [--mod FOLDER --game FOLDER --out FOLDER --library FOLDER]"));
                return 2;
            }
            var texts = new Texts(Value("--language") ?? "en-US");
            var studio = new Studio(Path.Combine(data, "endfield-studio"));
            string store = Value("--store") ?? Path.Combine(data, "data");
            using HttpClient client = connect();
            try
            {
                switch (args[0])
                {
                    case "ask": await AskAsync(); return 0;
                    case "prepare": return await PrepareAsync() ? 0 : 1;
                    case "clean": return Clean() ? 0 : 1;
                    case "run" when Value("--mod") is { } mod && Value("--game") is { } game && Value("--out") is { } folder: return await ConvertAsync(mod, game, folder) ? 0 : 1;
                    default: Say(("result", "failed"), ("text", "Unknown command: " + args[0])); return 2;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 3; }

            async Task AskAsync()
            {
                if (studio.Converter is not null) { Say(("ready", true)); return; }
                try
                {
                    StudioRelease release = await Studio.ReleaseAsync(client, stop);
                    Say(("ready", false), ("question", texts.FirstTime(release.Version)));
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException || ex is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    Say(("ready", false), ("text", texts.NoConnection), ("detail", ex.Message));
                }
            }

            bool Clean()
            {
                long bytes;
                try
                {
                    bytes = Studio.LeftoverBytes(store);
                    Studio.RemoveLeftovers(store);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say(("result", "failed"), ("text", texts.NotCleaned), ("detail", ex.Message)); return false; }
                Say(("result", "done"), ("text", texts.Cleaned(bytes)));
                return true;
            }

            async Task<bool> PrepareAsync()
            {
                try
                {
                    await studio.InstallAsync(client, await Studio.ReleaseAsync(client, stop), percent => Say(("progress", percent), ("text", texts.Downloading)), () => Say(("text", texts.Unpacking)), stop);
                    Say(("result", "done"), ("text", texts.Prepared));
                    return true;
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    Say(("result", "failed"), ("text", texts.NoConnection), ("detail", ex.Message));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    Say(("result", "failed"), ("text", texts.NotInstalled), ("detail", ex.Message));
                }
                return false;
            }

            async Task<bool> ConvertAsync(string mod, string game, string folder)
            {
                bool Fail(string text, string? detail = null) { Say(("result", "failed"), ("text", text), ("detail", detail)); return false; }
                // For trials: another copy than the plugin's own, and more arguments for it after "--".
                string[] more = Array.IndexOf(args, "--") is >= 0 and var end ? args[(end + 1)..] : [];
                string? program = Value("--studio") ?? studio.Converter;
                if (program is null) return Fail(texts.NotInstalled);
                IReadOnlyList<string> models = ModFolder.FindModels(mod);
                if (models.Count != 1) return Fail(models.Count == 0 ? texts.NoModel : texts.Modular);
                // A short path: the converter's own folders below it are long.
                string work = Path.Combine(Path.GetTempPath(), "imm-convert", Guid.NewGuid().ToString("N")[..8]), target = Path.Combine(folder, ModFolder.FreeId(Path.GetFileName(Path.TrimEndingDirectorySeparator(mod)), Value("--library")));
                try
                {
                    Directory.CreateDirectory(work);
                    (string? failure, StudioReport? report) = await Studio.ConvertAsync(program, models[0], target, game, work, store, (Value("--language") ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US",
                        more, (stage, percent) => Say(("progress", percent), ("text", texts.Step(stage))), stop);
                    if (failure is not null) return Fail(texts.Failed, failure);
                    string? less = report is null ? texts.Unsure
                        : report.LostSwitches + report.LostParts > 0 ? texts.Partly(report.LostSwitches, report.LostParts)
                        : report.Switches == 0 && ModFolder.HasSwitches(models[0]) ? texts.NoSwitches : null;
                    Say(("result", less is null ? "done" : "partly"), ("text", less ?? texts.Done), ("folder", target));
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { return Fail(texts.Failed, ex.Message); }
                finally
                {
                    try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }
}
