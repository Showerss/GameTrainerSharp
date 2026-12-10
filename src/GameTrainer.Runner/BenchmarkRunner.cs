using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using static TorchSharp.torch;

namespace GameTrainer.Runner;

/// <summary>
/// Shared scaffolding for multi-seed benchmark commands (<see cref="V1Command"/> and <see cref="V11SnakeCommand"/>):
/// CLI option parsing, non-overwrite evidence reservation, atomic artifact writes, operational failure reporting,
/// and the offline HTML replay viewer shell.
/// </summary>
internal static class BenchmarkRunner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal sealed record CommonOptions(
        string Version,
        int Episodes,
        string CatalogDirectory,
        IReadOnlyDictionary<string, string> RawFlags);

    internal sealed record SeedSchedule(
        int Seed,
        string Version,
        int EnvironmentSeed,
        int ActionSeed,
        int EvaluationSeed,
        int EvaluationActionSeed,
        int BaselineActionSeed)
    {
        internal static SeedSchedule Create(string benchmarkVersion, int seed) =>
            new(
                seed,
                $"{benchmarkVersion}-seed-{seed}",
                100 + seed,
                200 + seed,
                1000 + seed,
                3000 + seed,
                5000 + seed);
    }

    internal sealed record PlaybackTemplate(
        string TitleSuffix,
        string HeadingSuffix,
        string DescriptionHtml,
        int CanvasWidth,
        int CanvasHeight,
        int CanvasDisplayWidth,
        string CanvasBackground,
        string CanvasAriaLabel,
        int FrameDelayMs,
        string OptionLabelJs,
        string DecodePixelsJs,
        string StatusLineJs);

    internal sealed class BenchmarkContext : IDisposable
    {
        private readonly FileStream _reservation;

        internal BenchmarkContext(
            CatalogStore store,
            string benchmarkDirectory,
            string reportPath,
            string playbackPath,
            FileStream reservation)
        {
            Store = store;
            BenchmarkDirectory = benchmarkDirectory;
            ReportPath = reportPath;
            PlaybackPath = playbackPath;
            _reservation = reservation;
        }

        public CatalogStore Store { get; }
        public string BenchmarkDirectory { get; }
        public string ReportPath { get; }
        public string PlaybackPath { get; }

        public void Dispose() => _reservation.Dispose();
    }

    internal static CommonOptions ParseCommonOptions(
        string[] args,
        string defaultVersion,
        int defaultEpisodes,
        IReadOnlySet<string> allowedFlags,
        Func<string, ArgumentException> invalidOption)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index += 2)
        {
            var flag = args[index];
            if (!allowedFlags.Contains(flag) ||
                index + 1 >= args.Length ||
                args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(flag, args[index + 1]))
            {
                throw invalidOption(flag);
            }
        }

        var version = values.GetValueOrDefault("--version", defaultVersion);
        if (!Regex.IsMatch(version, @"\A[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?\z"))
            throw invalidOption("--version");

        var episodes = defaultEpisodes;
        if (values.TryGetValue("--episodes", out var value) && (!int.TryParse(value, out episodes) || episodes <= 0))
            throw invalidOption("--episodes");

        if (values.TryGetValue("--catalog", out var catalog) && string.IsNullOrWhiteSpace(catalog))
            throw invalidOption("--catalog");

        var directory = ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => Path.GetFullPath(catalog ?? CatalogStore.ResolveDefaultRootDirectory()), ("path", catalog));

        return new CommonOptions(version, episodes, directory, values);
    }

    internal static ArgumentException InvalidOption(string commandName, string usage, string option) =>
        ErrorDiagnostic.Annotate(
            new ArgumentException($"Invalid {commandName} option '{option}'. Use {usage}"),
            ErrorCodes.CliInvalidOption, ("option", option));

    internal static BenchmarkContext Reserve(string catalogDirectory, string version, string gameId, int seedCount)
    {
        var benchmarkDirectory = Path.Combine(catalogDirectory, "benchmarks", version);
        RequireAbsent(benchmarkDirectory);
        for (var seed = 1; seed <= seedCount; seed++)
        {
            RequireAbsent(Path.Combine(catalogDirectory, "runs", gameId, $"{version}-seed-{seed}"));
        }

        var store = new CatalogStore(catalogDirectory);
        var existing = store.GetGame(gameId);
        for (var seed = 1; seed <= seedCount; seed++)
        {
            var seedVersion = $"{version}-seed-{seed}";
            if (existing?.Versions.Any(entry =>
                    string.Equals(entry.Version, seedVersion, StringComparison.OrdinalIgnoreCase)) == true)
            {
                throw AlreadyExists(seedVersion);
            }
        }

        ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => Directory.CreateDirectory(benchmarkDirectory), ("path", benchmarkDirectory));
        var reservation = ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => new FileStream(Path.Combine(benchmarkDirectory, "run.lock"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None), ("path", benchmarkDirectory));

        return new BenchmarkContext(
            store,
            benchmarkDirectory,
            Path.Combine(benchmarkDirectory, "report.json"),
            Path.Combine(benchmarkDirectory, "playback.html"),
            reservation);
    }

    internal static void WriteJson<T>(string path, T value) =>
        WriteArtifact(path, JsonSerializer.Serialize(value, JsonOptions));

    internal static void WriteArtifact(string path, string content) =>
        ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed, () =>
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }, ("path", path));

    internal static int RunSingleThreaded(
        string version,
        Func<int> getActiveSeed,
        Func<int> body,
        Action<string> writeFailedReport,
        TextWriter error)
    {
        var originalThreads = get_num_threads();
        try
        {
            set_num_threads(1);
            return body();
        }
        catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
        {
            ErrorDiagnostic.Annotate(
                exception, null, ("benchmarkVersion", version), ("trainingSeed", getActiveSeed()));
            try
            {
                writeFailedReport(ErrorDiagnostic.Format(exception));
            }
            catch (Exception reportException) when (ErrorDiagnostic.IsOperational(reportException))
            {
                error.WriteLine(ErrorDiagnostic.Format(reportException));
            }
            throw;
        }
        finally
        {
            set_num_threads(originalThreads);
        }
    }

    internal static void WritePlaybackHtml<TEpisode>(
        string path,
        string version,
        IReadOnlyList<TEpisode> episodes,
        PlaybackTemplate template)
    {
        var data = JsonSerializer.Serialize(episodes, JsonOptions);
        var title = WebUtility.HtmlEncode(version);
        WriteArtifact(path, $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <title>GameTrainerSharp - {{title}}{{template.TitleSuffix}}</title>
              <style>
                body { font: 16px system-ui,sans-serif; background:#d4d0c8; color:#111;
                  max-width:760px; margin:32px auto; padding:16px; }
                canvas { width:{{template.CanvasDisplayWidth}}px; max-width:100%; height:auto; image-rendering:pixelated;
                  background:{{template.CanvasBackground}}; border:3px inset #eee; }
                button,select { font:inherit; margin:8px 8px 8px 0; padding:6px 12px; }
                #identity { overflow-wrap:anywhere; font-size:13px; } #status { font-weight:bold; }
              </style>
            </head>
            <body>
              <h1>GameTrainerSharp {{title}}{{template.HeadingSuffix}}</h1>
              {{template.DescriptionHtml}}
              <select id="episode" aria-label="Episode"></select><br>
              <canvas id="board" width="{{template.CanvasWidth}}" height="{{template.CanvasHeight}}" aria-label="{{template.CanvasAriaLabel}}"></canvas><br>
              <button id="play">Play</button><button id="restart">Replay</button>
              <p id="status"></p><p id="identity"></p>
              <script id="replay-data" type="application/json">{{data}}</script>
              <script>
                const episodes = JSON.parse(document.getElementById('replay-data').textContent);
                const selector = document.getElementById('episode');
                const canvas = document.getElementById('board'), context = canvas.getContext('2d');
                const play = document.getElementById('play');
                let frameIndex = 0, timer = null;
                episodes.forEach((episode, index) => {
                  const option = document.createElement('option');
                  option.value = index;
                  {{template.OptionLabelJs}}
                  selector.appendChild(option);
                });
                function stop() { clearTimeout(timer); timer = null; play.textContent = 'Play'; }
                function draw() {
                  const episode = episodes[Number(selector.value)], frame = episode.frames[frameIndex];
                  const image = context.createImageData({{template.CanvasWidth}}, {{template.CanvasHeight}});
                  {{template.DecodePixelsJs}}
                  context.putImageData(image, 0, 0);
                  {{template.StatusLineJs}}
                  document.getElementById('identity').textContent = `Training seed ${episode.seed}; `
                    + `evaluation seed ${episode.evaluationSeed}; checkpoint: ${episode.checkpointPath}`;
                }
                function advance() {
                  const episode = episodes[Number(selector.value)];
                  if (frameIndex < episode.frames.length - 1) {
                    frameIndex++; draw(); timer = setTimeout(advance, {{template.FrameDelayMs}});
                  }
                  else stop();
                }
                play.onclick = () => {
                  if (timer !== null) { stop(); return; }
                  if (frameIndex === episodes[Number(selector.value)].frames.length - 1) frameIndex = 0;
                  draw(); play.textContent = 'Pause'; timer = setTimeout(advance, {{template.FrameDelayMs}});
                };
                document.getElementById('restart').onclick = () => { stop(); frameIndex = 0; draw(); };
                selector.onchange = () => { stop(); frameIndex = 0; draw(); };
                draw();
              </script>
            </body>
            </html>
            """);
    }

    private static InvalidOperationException AlreadyExists(string path) =>
        ErrorDiagnostic.Annotate(
            new InvalidOperationException(
                $"Benchmark or model run already exists: '{path}'. " +
                "Choose a new --version; existing evidence is never overwritten."),
            ErrorCodes.BenchmarkAlreadyExists, ("path", path));

    private static void RequireAbsent(string path)
    {
        try
        {
            File.GetAttributes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        throw AlreadyExists(path);
    }
}
