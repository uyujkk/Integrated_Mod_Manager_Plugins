using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

if (SpareGraphics.CalledFor(Environment.ProcessPath) is { } texconv) return SpareGraphics.Call(texconv, args, Environment.GetEnvironmentVariable(SpareGraphics.AdapterSetting));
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
                        else if (value is Action<Utf8JsonWriter> write) { writer.WritePropertyName(name); write(writer); }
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
                Say(("result", "failed"), ("text", "Usage: efmi-to-eff ask|state|prepare|run|clean --data FOLDER [--language zh-CN] [--mod FOLDER --game FOLDER --out FOLDER --library FOLDER]"));
                return 2;
            }
            var texts = new Texts(Value("--language") ?? "en-US");
            string store = Value("--store") ?? Path.Combine(data, "data");
            Studio studio = Value("--blender") is { } blender ? new(data, store) { UsersBlender = blender } : new(data, store);
            using HttpClient client = connect();
            try
            {
                switch (args[0])
                {
                    case "ask": await AskAsync(); return 0;
                    case "state": await StateAsync(); return 0;
                    case "prepare": return await PrepareAsync() ? 0 : 1;
                    case "clean": return Clean() ? 0 : 1;
                    case "run" when Value("--mod") is { } mod && Value("--game") is { } game && Value("--out") is { } folder:
                        bool converted = await ConvertAsync(mod, game, folder);
                        Studio.TrimLeftovers(store);
                        return converted ? 0 : 1;
                    default: Say(("result", "failed"), ("text", "Unknown command: " + args[0])); return 2;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 3; }

            async Task AskAsync()
            {
                if (studio.IsReady) { Say(("ready", true)); return; }
                ToolList list = await ToolList.LoadAsync(client, data, now: false, stop);
                Say(("ready", false), ("question", texts.FirstTime(list.Studio.Version, studio.MissingBytes(list))));
            }

            // What it works with, for the manager's list; nothing is downloaded or changed.
            async Task StateAsync()
            {
                (string Name, Version? Version, Version Newest, bool YourOwn)[] modules = [.. studio.Modules(await ToolList.LoadAsync(client, data, args.Contains("--fresh"), stop))];
                Say(("result", "done"), ("modules", (Action<Utf8JsonWriter>)(writer =>
                {
                    writer.WriteStartArray();
                    foreach ((string name, Version? version, Version newest, bool yours) in modules)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", name);
                        writer.WriteString("version", yours ? texts.YourOwn : version?.ToString() ?? string.Empty);
                        // Offline it only knows the versions it was built with, which may be older ones.
                        if (!yours && (version is null || newest > version)) writer.WriteString("newest", newest.ToString());
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                })));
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
                    Directory.CreateDirectory(data);
                    await studio.InstallAsync(client, await ToolList.LoadAsync(client, data, now: true, stop), percent => Say(("progress", percent), ("text", texts.Downloading)), stop);
                    Say(("result", "done"), ("text", texts.Prepared));
                    return true;
                }
                catch (Exception ex) when (ex is HttpRequestException or HttpIOException || ex is OperationCanceledException && !stop.IsCancellationRequested)
                {
                    Say(("result", "failed"), ("text", texts.NoConnection), ("detail", ex.Message));
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Say(("result", "failed"), ("text", texts.NotInstalled), ("detail", ex.Message));
                }
                return false;
            }

            // The first question says that this happens. Whatever fails, the version that is there goes on working.
            async Task UpdateAsync()
            {
                try
                {
                    ToolList list = await ToolList.LoadAsync(client, data, now: false, stop);
                    if (!studio.IsCurrent(list)) await studio.InstallAsync(client, list, percent => Say(("progress", percent), ("text", texts.Updating)), stop);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException || ex is OperationCanceledException && !stop.IsCancellationRequested) { }
            }

            async Task<bool> ConvertAsync(string mod, string game, string folder)
            {
                bool Fail(string text, string? detail = null) { Say(("result", "failed"), ("text", text), ("detail", detail)); return false; }
                // Set by a manager that takes more than one Mod from a conversion.
                bool takesSeveral = args.Contains("--several");
                // For trials: another copy than the plugin's own, and more arguments for it after "--".
                string[] more = [.. Options.Arguments(args), .. Array.IndexOf(args, "--") is >= 0 and var end ? args[(end + 1)..] : []];
                IReadOnlyList<string> models = ModFolder.FindModels(mod);
                if (models.Count == 0) return Fail(texts.NoModel);
                IReadOnlyList<string> separate = ModParts.Separate(mod, models);
                if (models.Count > 1 && separate.Count == 0) return Fail(texts.Modular);
                if (separate.Count > 0 && !takesSeveral) return Fail(texts.Separate(separate.Select(path => Path.GetFileName(path))));
                if (Value("--studio") is null && studio.IsReady) await UpdateAsync();
                string? program = Value("--studio") ?? studio.Converter;
                if (program is null) return Fail(texts.NotInstalled);
                // Before that version two groups moved the same bone in some Mods, and EFF refuses the whole model then.
                if (more.Contains("--physics") && Studio.VersionOf(program) is { } version && version < Studio.FirstWithPhysics) return Fail(texts.NoPhysics(version, Studio.FirstWithPhysics));
                if (separate.Count == 0)
                {
                    (string result, string text, string? made, string? detail, string? output) = await ConvertOneAsync(program, mod, models[0], game, folder, more, 0, 1);
                    Say(("result", result), ("text", text), ("folder", made), ("detail", detail), ("output", output), ("hints", detail is null || output is null ? null : string.Join(' ', Options.Hints(detail))));
                    return made is not null;
                }

                var done = new List<(string Name, string Folder)>();
                var notes = new List<string>();
                string? reason = null, last = null;
                for (int at = 0; at < separate.Count; at++)
                {
                    string name = Path.GetFileName(separate[at]);
                    (string result, string text, string? made, string? detail, string? output) = await ConvertOneAsync(program, separate[at], models[at], game, folder, more, at, separate.Count);
                    if (made is not null) done.Add((name, made));
                    if (result != "done") notes.Add(texts.Named(name, text));
                    if (made is null) (reason, last) = (detail, output);
                }
                if (done.Count == 0) { Say(("result", "failed"), ("text", texts.Failed), ("detail", reason), ("output", last), ("hints", string.Join(' ', Options.Hints(reason ?? string.Empty)))); return false; }
                Say(("result", notes.Count == 0 ? "done" : "partly"), ("text", string.Join(texts.IsChinese ? "；" : "; ", notes.Prepend(texts.Several(done.Count, separate.Count)))), ("folder", done[0].Folder), ("output", last),
                    ("mods", (Action<Utf8JsonWriter>)(writer =>
                    {
                        writer.WriteStartArray();
                        foreach ((string name, string made) in done)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("name", name);
                            writer.WriteString("folder", made);
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                    })));
                return true;
            }

            // One Mod, the at-th of all that are converted in this call.
            async Task<(string Result, string Text, string? Made, string? Detail, string? Output)> ConvertOneAsync(string program, string mod, string model, string game, string folder, string[] more, int at, int all)
            {
                // A short path: the converter's own folders below it are long.
                string work = Path.Combine(Path.GetTempPath(), "imm-convert", Guid.NewGuid().ToString("N")[..8]), id = ModFolder.FreeId(Path.GetFileName(Path.TrimEndingDirectorySeparator(mod)), Value("--library")), target = Path.Combine(folder, id);
                for (int number = 2; Directory.Exists(target); number++) target = Path.Combine(folder, $"{id}-{number}");
                try
                {
                    Directory.CreateDirectory(work);
                    string times = Path.Combine(data, "times.json");
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var progress = new ConversionProgress(ConversionProgress.Load(times), () => watch.Elapsed.TotalSeconds);
                    (int Percent, int Step, bool Reads) shown = (-1, 0, false);
                    // The lines come from the converter's readers, the moving on from here.
                    var turn = new object();
                    string? written = null;
                    void Tell(string? log = null)
                    {
                        lock (turn)
                        {
                            // While it reads the game, the converter repeats one line with every bit of progress.
                            if (log == written) log = null;
                            written = log ?? written;
                            var now = (progress.Percent, progress.Step, progress.ReadsTheGame);
                            if (log is null && now == shown) return;
                            shown = now;
                            string step = texts.Step(shown.Step, shown.Reads);
                            Say(("progress", (at * 100 + shown.Percent) / all), ("text", all == 1 ? step : texts.Of(at + 1, all, step)), ("step", shown.Step + 1), ("steps", ConversionProgress.Steps), ("log", log));
                        }
                    }
                    Tell();
                    Task<(string? Failure, string Output, StudioReport? Report)> converting = studio.ConvertAsync(program, model, target, game, work, texts.IsChinese ? "zh-CN" : "en-US", more, Options.UsesSpareGraphics(args),
                        (stage, percent) => { lock (turn) progress.Report(stage, percent); Tell(); }, line => { if (KeyLines.Pick(line, texts) is { } log) Tell(log); }, stop);
                    while (await Task.WhenAny(converting, Task.Delay(300, CancellationToken.None)) != converting) Tell();
                    (string? failure, string output, StudioReport? report) = await converting;
                    if (failure is null && progress.Finish() is { } took) ConversionProgress.Save(times, took);
                    if (failure is not null)
                    {
                        string why = !failure.Contains("no reconstructed EFMI objects", StringComparison.Ordinal) ? texts.Failed
                            : ModParts.Missing(mod) is { } part ? texts.AddOn(part) : texts.Unreadable;
                        return ("failed", why, null, failure, output);
                    }
                    string? less = report is null ? texts.Unsure
                        : report.LostSwitches + report.LostParts > 0 ? texts.Partly(report.LostSwitches, report.LostParts)
                        : report.Switches == 0 && ModFolder.HasSwitches(model) ? texts.NoSwitches : null;
                    if (!LocalPaths.Remove(target)) less = texts.NamesFolders(less ?? texts.Done);
                    ModFolder.ShareAsItsFolder(target);
                    return (less is null ? "done" : "partly", less ?? texts.Done, target, null, null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { return ("failed", texts.Failed, null, ex.Message, null); }
                finally
                {
                    try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }
}
