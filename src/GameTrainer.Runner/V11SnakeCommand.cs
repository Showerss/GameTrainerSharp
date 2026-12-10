using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameTrainer.Brain;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;
using GameTrainer.GameBoy.Snake;
using static TorchSharp.torch;

namespace GameTrainer.Runner;

/// <summary>
/// Runs the five-seed, pixel-only Game Boy Snake (<c>gb-snake</c>) v1.1 qualification milestone
/// and writes saved-model evidence (<c>report.json</c>, offline <c>playback.html</c>, and catalog runs).
/// </summary>
public static class V11SnakeCommand
{
    private const int SeedCount = 5;
    private const int DefaultTrainingEpisodes = 2000;
    private const int DefaultEvaluationEpisodes = 20;
    private const int ReplayEpisodeCount = 3;
    private const float TargetMeanApples = 3.0f;
    private const float MinRandomMultiplier = 3.0f;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private sealed record Options(
        string Version,
        int Episodes,
        string CatalogDirectory,
        string? RomPath,
        string? CorePath);

    private sealed record Evaluation(
        int Episodes,
        int Deaths,
        int Truncations,
        int TotalSteps,
        float MeanApples,
        int MaxApples,
        float MeanReward,
        float TargetMetRate);

    private sealed record SeedResult(
        int Seed,
        int EnvironmentSeed,
        int ActionSeed,
        int EvaluationSeed,
        int EvaluationActionSeed,
        int BaselineActionSeed,
        string Version,
        string CheckpointPath,
        double TrainingSeconds,
        double EvaluationSeconds,
        Evaluation Evaluation,
        Evaluation RandomBaseline);

    private sealed record Report(
        string Version,
        string GameId,
        string Status,
        bool Passed,
        float TargetMeanApples,
        float MinRandomMultiplier,
        float? AggregateMeanApples,
        float? RandomMeanApples,
        int RequiredSeeds,
        int EvaluationEpisodesPerSeed,
        int CpuThreads,
        string Runtime,
        TrainingConfig Config,
        StartLayoutRange TrainingLayouts,
        StartLayoutRange EvaluationLayouts,
        IReadOnlyList<SeedResult> Runs,
        string? Failure = null);

    private sealed record ReplayFrame(
        int Step,
        int? Action,
        string ActionName,
        float Reward,
        int Apples,
        string RgbRle);

    private sealed record ReplayEpisode(
        int Seed,
        int EvaluationSeed,
        int Episode,
        int StartLayout,
        string CheckpointPath,
        int Apples,
        bool Died,
        bool Truncated,
        IReadOnlyList<ReplayFrame> Frames);

    /// <summary>
    /// Executes the <c>v1.1</c> Game Boy Snake benchmark. Returns <c>0</c> on qualification,
    /// <c>2</c> on a completed below-target run, or propagates an operational failure.
    /// </summary>
    /// <param name="args">Subcommand arguments following <c>v1.1</c>.</param>
    /// <param name="output">Standard output writer for progress messages.</param>
    /// <param name="error">Error writer for secondary diagnostic failures.</param>
    /// <param name="coreFactory">
    /// Optional <see cref="IGameBoyCore"/> factory override for deterministic testing.
    /// </param>
    /// <param name="evaluationEpisodesOverride">Optional override for held-out evaluation episodes per seed.</param>
    /// <returns><c>0</c> if qualified, <c>2</c> if completed below target.</returns>
    public static int Run(
        string[] args,
        TextWriter output,
        TextWriter error,
        Func<IGameBoyCore>? coreFactory = null,
        int? evaluationEpisodesOverride = null)
    {
        var options = ParseOptions(args);
        var evaluationEpisodes = evaluationEpisodesOverride ?? DefaultEvaluationEpisodes;
        if (evaluationEpisodes <= 0)
            throw InvalidOption("--episodes");

        var descriptor = new GbSnakeDescriptor(
            romPath: options.RomPath,
            corePath: options.CorePath,
            coreFactory: coreFactory);

        var benchmarkDirectory = Path.Combine(options.CatalogDirectory, "benchmarks", options.Version);
        RequireAbsent(benchmarkDirectory);
        for (var seed = 1; seed <= SeedCount; seed++)
            RequireAbsent(Path.Combine(
                options.CatalogDirectory, "runs", descriptor.Id, $"{options.Version}-seed-{seed}"));

        var store = new CatalogStore(options.CatalogDirectory);
        var existing = store.GetGame(descriptor.Id);
        for (var seed = 1; seed <= SeedCount; seed++)
        {
            if (existing?.Versions.Any(version =>
                    string.Equals(
                        version.Version, $"{options.Version}-seed-{seed}", StringComparison.OrdinalIgnoreCase)) == true)
                throw AlreadyExists($"{options.Version}-seed-{seed}");
        }

        ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => Directory.CreateDirectory(benchmarkDirectory), ("path", benchmarkDirectory));
        using var reservation = ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => new FileStream(Path.Combine(benchmarkDirectory, "run.lock"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None), ("path", benchmarkDirectory));

        var reportPath = Path.Combine(benchmarkDirectory, "report.json");
        var playbackPath = Path.Combine(benchmarkDirectory, "playback.html");
        var config = new TrainingConfig(
            TotalEpisodes: options.Episodes,
            BatchEpisodes: 16,
            UpdateEpochs: 6,
            LearningRate: 1e-3f,
            Gamma: 0.99f,
            EntropyCoeff: 0.01f,
            GaeLambda: 0.95f,
            MinibatchSize: 64,
            MaxGradNorm: 0.5f,
            FinalEvaluationEpisodes: 0);

        var results = new List<SeedResult>();
        var replay = new List<ReplayEpisode>();
        var report = new Report(
            options.Version,
            descriptor.Id,
            "Running",
            false,
            TargetMeanApples,
            MinRandomMultiplier,
            null,
            null,
            SeedCount,
            evaluationEpisodes,
            1,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            config,
            GbSnakeProfile.TrainingLayouts,
            GbSnakeProfile.EvaluationLayouts,
            []);
        WriteReport(reportPath, report);

        var originalThreads = get_num_threads();
        var activeSeed = 0;
        try
        {
            set_num_threads(1);
            store.RegisterGame(descriptor);
            output.WriteLine($"=== v1.1: Visual / Scratch / {descriptor.DisplayName} ===");
            output.WriteLine(
                $"Five seeds, {config.TotalEpisodes} training episodes each; " +
                $"target >= {TargetMeanApples:0.0} mean apples and > {MinRandomMultiplier:0.#}x random.");
            output.WriteLine(
                $"Training layouts {FormatLayouts(GbSnakeProfile.TrainingLayouts)}; " +
                $"held-out evaluation layouts {FormatLayouts(GbSnakeProfile.EvaluationLayouts)}.");
            output.WriteLine($"Evidence: {benchmarkDirectory}");

            for (var seed = 1; seed <= SeedCount; seed++)
            {
                activeSeed = seed;
                var version = $"{options.Version}-seed-{seed}";
                var environmentSeed = 100 + seed;
                var actionSeed = 200 + seed;
                var evaluationSeed = 1000 + seed;
                var evaluationActionSeed = 3000 + seed;
                var baselineActionSeed = 5000 + seed;
                var checkpointPath = store.GetWeightsPath(descriptor.Id, version);
                output.WriteLine($"Seed {seed}/{SeedCount}: training Game Boy Snake from pixels...");
                manual_seed(seed);

                var timer = Stopwatch.StartNew();
                using (var student = new ModularPolicy(descriptor.Spec, TrainingModality.Visual))
                using (var trainEnv = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(environmentSeed)))
                {
                    new GenerationalPpoTrainer().Train(
                        trainEnv,
                        student,
                        config: config,
                        rng: new Random(actionSeed),
                        onMetric: metric =>
                        {
                            store.AppendMetricPoint(descriptor.Id, version, metric);
                            if (metric.Episode % 100 == 0 || metric.Episode == config.TotalEpisodes)
                                output.WriteLine(
                                    $"  Seed {seed}: episode {metric.Episode}/{config.TotalEpisodes}, " +
                                    $"mean reward {metric.MeanReward:+0.00;-0.00}");
                        },
                        onLog: line => store.AppendLogLine(descriptor.Id, version, line));
                    student.SaveWeights(checkpointPath);
                }

                var trainingSeconds = timer.Elapsed.TotalSeconds;
                timer.Restart();

                Evaluation evaluation;
                using (var reloaded = new ModularPolicy(descriptor.Spec, TrainingModality.Visual))
                {
                    reloaded.LoadWeights(checkpointPath);
                    reloaded.eval();
                    evaluation = Evaluate(
                        descriptor,
                        reloaded,
                        evaluationEpisodes,
                        evaluationSeed,
                        evaluationActionSeed,
                        checkpointPath,
                        seed == 1 ? replay : null,
                        seed);
                }

                var baseline = Evaluate(
                    descriptor,
                    policy: null,
                    evaluationEpisodes,
                    evaluationSeed,
                    baselineActionSeed,
                    checkpointPath: string.Empty,
                    replay: null);

                results.Add(new SeedResult(
                    seed,
                    environmentSeed,
                    actionSeed,
                    evaluationSeed,
                    evaluationActionSeed,
                    baselineActionSeed,
                    version,
                    checkpointPath,
                    trainingSeconds,
                    timer.Elapsed.TotalSeconds,
                    evaluation,
                    baseline));

                var (weightsRel, metricsRel, logRel) = CatalogStore.GetRelativeRunPaths(descriptor.Id, version);
                store.RecordModelVersion(descriptor.Id, new ModelVersionEntry(
                    version,
                    TrainingModality.Visual,
                    GenerationalMode.Scratch,
                    null,
                    DateTimeOffset.UtcNow,
                    evaluation.MeanReward,
                    evaluation.TargetMetRate,
                    config.TotalEpisodes,
                    weightsRel,
                    metricsRel,
                    logRel));
                store.AppendLogLine(descriptor.Id, version,
                    $"Saved checkpoint evaluation: mean apples {evaluation.MeanApples:0.00} " +
                    $"(max {evaluation.MaxApples}), random {baseline.MeanApples:0.00}; " +
                    $"evaluation seed {evaluationSeed}.");

                report = report with { Runs = results.ToArray() };
                WriteReport(reportPath, report);
                if (seed == 1)
                    WritePlayback(playbackPath, options.Version, replay);

                output.WriteLine(
                    $"Seed {seed}: reloaded model {evaluation.MeanApples:0.00} apples " +
                    $"(max {evaluation.MaxApples}), random {baseline.MeanApples:0.00}; " +
                    $"training {trainingSeconds:0.0}s.");
            }

            var aggregateApples = results.Average(r => r.Evaluation.MeanApples);
            var randomApples = results.Average(r => r.RandomBaseline.MeanApples);
            var passed = aggregateApples >= TargetMeanApples && aggregateApples > randomApples * MinRandomMultiplier;

            report = report with
            {
                Status = passed ? "Passed" : "NotQualified",
                Passed = passed,
                AggregateMeanApples = aggregateApples,
                RandomMeanApples = randomApples
            };
            WriteReport(reportPath, report);

            output.WriteLine(
                $"{(passed ? "PASS" : "NOT QUALIFIED")}: five-seed saved-model mean apples " +
                $"{aggregateApples:0.00}; random {randomApples:0.00}.");
            output.WriteLine($"Report: {reportPath}");
            output.WriteLine($"Watch:  {playbackPath}");
            return passed ? 0 : 2;
        }
        catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
        {
            ErrorDiagnostic.Annotate(
                exception, null, ("benchmarkVersion", options.Version), ("trainingSeed", activeSeed));
            try
            {
                WriteReport(reportPath, report with { Status = "Failed", Failure = ErrorDiagnostic.Format(exception) });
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

    private static Options ParseOptions(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index += 2)
        {
            var flag = args[index];
            if (flag is not ("--version" or "--episodes" or "--catalog" or "--rom" or "--core") ||
                index + 1 >= args.Length ||
                args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(flag, args[index + 1]))
                throw InvalidOption(flag);
        }

        var version = values.GetValueOrDefault("--version", "v1.1");
        if (!Regex.IsMatch(version, @"\A[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?\z"))
            throw InvalidOption("--version");

        var episodes = DefaultTrainingEpisodes;
        if (values.TryGetValue("--episodes", out var value) && (!int.TryParse(value, out episodes) || episodes <= 0))
            throw InvalidOption("--episodes");

        if (values.TryGetValue("--catalog", out var catalog) && string.IsNullOrWhiteSpace(catalog))
            throw InvalidOption("--catalog");

        if (values.TryGetValue("--rom", out var romPath) && string.IsNullOrWhiteSpace(romPath))
            throw InvalidOption("--rom");

        if (values.TryGetValue("--core", out var corePath) && string.IsNullOrWhiteSpace(corePath))
            throw InvalidOption("--core");

        var directory = ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => Path.GetFullPath(catalog ?? CatalogStore.ResolveDefaultRootDirectory()), ("path", catalog));

        return new Options(version, episodes, directory, romPath, corePath);
    }

    private static ArgumentException InvalidOption(string option) =>
        ErrorDiagnostic.Annotate(
            new ArgumentException(
                $"Invalid v1.1 option '{option}'. Use --version <unique-name>, --episodes <positive-count>, " +
                "--catalog <directory>, --rom <path>, --core <path>."),
            ErrorCodes.CliInvalidOption, ("option", option));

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

    private static Evaluation Evaluate(
        GbSnakeDescriptor descriptor,
        ModularPolicy? policy,
        int evaluationEpisodes,
        int evaluationSeed,
        int actionSeed,
        string checkpointPath,
        List<ReplayEpisode>? replay,
        int trainingSeed = 0)
    {
        // Checkpoints and the random baseline are scored on held-out start layouts the policy never trained on.
        using var environment = (GameBoyEnvironment)descriptor.CreateEnvironment(
            new Random(evaluationSeed),
            GbSnakeProfile.EvaluationLayouts);
        var actionRng = new Random(actionSeed);

        var totalReward = 0f;
        var totalApples = 0;
        var maxApples = 0;
        var totalSteps = 0;
        var deaths = 0;
        var truncations = 0;
        var targetMet = 0;

        for (var episode = 0; episode < evaluationEpisodes; episode++)
        {
            environment.Reset();
            // Track peak score because GbSnakeProfile.ReadWramState returns Score=0
            // when the 0xFFFF death sentinel is written.
            var peakApples = Math.Max(0, environment.LastScore);
            var frames = replay is not null && episode < ReplayEpisodeCount ? new List<ReplayFrame>() : null;
            frames?.Add(CaptureFrame(environment, step: 0, action: null, reward: 0f, apples: peakApples));

            StepOutcome outcome;
            var step = 0;
            do
            {
                var action = policy is null
                    ? actionRng.Next(environment.Spec.ActionCount)
                    : policy.SampleAction(environment, actionRng).ActionIndex;
                outcome = environment.Step(action);
                step++;
                totalReward += outcome.Reward;
                totalSteps++;
                if (!outcome.Terminated && environment.LastScore > peakApples)
                    peakApples = environment.LastScore;

                frames?.Add(CaptureFrame(environment, step, action, outcome.Reward, peakApples));
            } while (!outcome.Done);

            totalApples += peakApples;
            if (peakApples > maxApples)
                maxApples = peakApples;
            if (peakApples >= TargetMeanApples)
                targetMet++;
            if (outcome.Terminated)
                deaths++;
            else if (outcome.Truncated)
                truncations++;

            if (frames is not null)
            {
                replay!.Add(new ReplayEpisode(
                    trainingSeed,
                    evaluationSeed,
                    episode + 1,
                    environment.CurrentStartLayout,
                    checkpointPath,
                    peakApples,
                    outcome.Terminated,
                    outcome.Truncated,
                    frames));
            }
        }

        return new Evaluation(
            evaluationEpisodes,
            deaths,
            truncations,
            totalSteps,
            (float)totalApples / evaluationEpisodes,
            maxApples,
            totalReward / evaluationEpisodes,
            (float)targetMet / evaluationEpisodes);
    }

    private static ReplayFrame CaptureFrame(
        GameBoyEnvironment environment,
        int step,
        int? action,
        float reward,
        int apples)
    {
        var rgb = environment.LastRawRgb24Frame;
        var encoded = EncodeRgb24Rle(rgb);
        return new ReplayFrame(
            step,
            action,
            action is null ? "Start" : environment.Spec.ActionNames[action.Value],
            reward,
            apples,
            Convert.ToBase64String(encoded));
    }

    private static byte[] EncodeRgb24Rle(ReadOnlySpan<byte> rgb24)
    {
        var pixelCount = rgb24.Length / 3;
        var output = new List<byte>(pixelCount / 4);
        var i = 0;
        while (i < pixelCount)
        {
            var offset = i * 3;
            var r = rgb24[offset];
            var g = rgb24[offset + 1];
            var b = rgb24[offset + 2];
            var run = 1;
            while (i + run < pixelCount && run < 255)
            {
                var next = (i + run) * 3;
                if (rgb24[next] != r || rgb24[next + 1] != g || rgb24[next + 2] != b)
                    break;
                run++;
            }

            output.Add((byte)run);
            output.Add(r);
            output.Add(g);
            output.Add(b);
            i += run;
        }

        return output.ToArray();
    }

    private static string FormatLayouts(StartLayoutRange layouts) =>
        $"{layouts.First}..{layouts.First + layouts.Count - 1}";

    private static void WriteReport(string path, Report report) =>
        WriteArtifact(path, JsonSerializer.Serialize(report, JsonOptions));

    private static void WriteArtifact(string path, string content) =>
        ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed, () =>
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }, ("path", path));

    private static void WritePlayback(string path, string version, IReadOnlyList<ReplayEpisode> episodes)
    {
        var data = JsonSerializer.Serialize(episodes, JsonOptions);
        var title = WebUtility.HtmlEncode(version);
        WriteArtifact(path, $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width,initial-scale=1">
              <title>GameTrainerSharp - {{title}} Game Boy Snake playback</title>
              <style>
                body { font: 16px system-ui,sans-serif; background:#d4d0c8; color:#111;
                  max-width:760px; margin:32px auto; padding:16px; }
                canvas { width:480px; max-width:100%; height:auto; image-rendering:pixelated;
                  background:#0f380f; border:3px inset #eee; }
                button,select { font:inherit; margin:8px 8px 8px 0; padding:6px 12px; }
                #identity { overflow-wrap:anywhere; font-size:13px; } #status { font-weight:bold; }
              </style>
            </head>
            <body>
              <h1>GameTrainerSharp {{title}} — Game Boy Snake</h1>
              <p>Saved visual policy, trained from pixels in SameBoy (160x144 native LCD frames).</p>
              <p>These are the first {{episodes.Count}} evaluation episodes from Seed 1, selected before outcomes
                were known, on held-out apple layouts never seen in training.</p>
              <select id="episode" aria-label="Episode"></select><br>
              <canvas id="board" width="160" height="144" aria-label="Recorded Game Boy Snake frame"></canvas><br>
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
                  const endTag = episode.died ? 'Died' : (episode.truncated ? 'Truncated' : 'Done');
                  option.textContent = `Episode ${episode.episode} (layout ${episode.startLayout}): `
                    + `${episode.apples} apple(s) - ${endTag}`;
                  selector.appendChild(option);
                });
                function stop() { clearTimeout(timer); timer = null; play.textContent = 'Play'; }
                function draw() {
                  const episode = episodes[Number(selector.value)], frame = episode.frames[frameIndex];
                  const bytes = atob(frame.rgbRle), image = context.createImageData(160, 144);
                  let dst = 0;
                  for (let i = 0; i < bytes.length; i += 4) {
                    const count = bytes.charCodeAt(i);
                    const r = bytes.charCodeAt(i + 1), g = bytes.charCodeAt(i + 2), b = bytes.charCodeAt(i + 3);
                    for (let k = 0; k < count && dst < image.data.length; k++) {
                      image.data[dst++] = r;
                      image.data[dst++] = g;
                      image.data[dst++] = b;
                      image.data[dst++] = 255;
                    }
                  }
                  context.putImageData(image, 0, 0);
                  const outcome = frameIndex === episode.frames.length - 1
                    ? (episode.died ? ' - DIED' : (episode.truncated ? ' - TRUNCATED' : ''))
                    : '';
                  document.getElementById('status').textContent = `Step ${frame.step}: ${frame.actionName} | `
                    + `Apples: ${frame.apples} | Reward: ${frame.reward.toFixed(3)}${outcome}`;
                  document.getElementById('identity').textContent = `Training seed ${episode.seed}; `
                    + `evaluation seed ${episode.evaluationSeed}; checkpoint: ${episode.checkpointPath}`;
                }
                function advance() {
                  const episode = episodes[Number(selector.value)];
                  if (frameIndex < episode.frames.length - 1) {
                    frameIndex++; draw(); timer = setTimeout(advance, 120);
                  }
                  else stop();
                }
                play.onclick = () => {
                  if (timer !== null) { stop(); return; }
                  if (frameIndex === episodes[Number(selector.value)].frames.length - 1) frameIndex = 0;
                  draw(); play.textContent = 'Pause'; timer = setTimeout(advance, 120);
                };
                document.getElementById('restart').onclick = () => { stop(); frameIndex = 0; draw(); };
                selector.onchange = () => { stop(); frameIndex = 0; draw(); };
                draw();
              </script>
            </body>
            </html>
            """);
    }
}
