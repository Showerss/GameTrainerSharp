using System.Diagnostics;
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

    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--version",
        "--episodes",
        "--catalog",
        "--rom",
        "--core"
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

        using var context = BenchmarkRunner.Reserve(options.CatalogDirectory, options.Version, descriptor.Id, SeedCount);
        var store = context.Store;
        var benchmarkDirectory = context.BenchmarkDirectory;
        var reportPath = context.ReportPath;
        var playbackPath = context.PlaybackPath;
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
        BenchmarkRunner.WriteJson(reportPath, report);

        var activeSeed = 0;
        return BenchmarkRunner.RunSingleThreaded(
            options.Version,
            () => activeSeed,
            () =>
            {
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
                    var schedule = BenchmarkRunner.SeedSchedule.Create(options.Version, seed);
                    var version = schedule.Version;
                    var checkpointPath = store.GetWeightsPath(descriptor.Id, version);
                    output.WriteLine($"Seed {seed}/{SeedCount}: training Game Boy Snake from pixels...");
                    manual_seed(seed);

                    var timer = Stopwatch.StartNew();
                    using (var student = new ModularPolicy(descriptor.Spec, TrainingModality.Visual))
                    using (var trainEnv = (GameBoyEnvironment)descriptor.CreateEnvironment(new Random(schedule.EnvironmentSeed)))
                    {
                        new GenerationalPpoTrainer().Train(
                            trainEnv,
                            student,
                            config: config,
                            rng: new Random(schedule.ActionSeed),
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
                            schedule.EvaluationSeed,
                            schedule.EvaluationActionSeed,
                            checkpointPath,
                            seed == 1 ? replay : null,
                            seed);
                    }

                    var baseline = Evaluate(
                        descriptor,
                        policy: null,
                        evaluationEpisodes,
                        schedule.EvaluationSeed,
                        schedule.BaselineActionSeed,
                        checkpointPath: string.Empty,
                        replay: null);

                    results.Add(new SeedResult(
                        seed,
                        schedule.EnvironmentSeed,
                        schedule.ActionSeed,
                        schedule.EvaluationSeed,
                        schedule.EvaluationActionSeed,
                        schedule.BaselineActionSeed,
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
                        $"evaluation seed {schedule.EvaluationSeed}.");

                    report = report with { Runs = results.ToArray() };
                    BenchmarkRunner.WriteJson(reportPath, report);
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
                BenchmarkRunner.WriteJson(reportPath, report);

                output.WriteLine(
                    $"{(passed ? "PASS" : "NOT QUALIFIED")}: five-seed saved-model mean apples " +
                    $"{aggregateApples:0.00}; random {randomApples:0.00}.");
                output.WriteLine($"Report: {reportPath}");
                output.WriteLine($"Watch:  {playbackPath}");
                return passed ? 0 : 2;
            },
            failure => BenchmarkRunner.WriteJson(reportPath, report with { Status = "Failed", Failure = failure }),
            error);
    }

    private static Options ParseOptions(string[] args)
    {
        var common = BenchmarkRunner.ParseCommonOptions(
            args, "v1.1", DefaultTrainingEpisodes, AllowedFlags, InvalidOption);

        if (common.RawFlags.TryGetValue("--rom", out var romPath) && string.IsNullOrWhiteSpace(romPath))
            throw InvalidOption("--rom");

        if (common.RawFlags.TryGetValue("--core", out var corePath) && string.IsNullOrWhiteSpace(corePath))
            throw InvalidOption("--core");

        return new Options(common.Version, common.Episodes, common.CatalogDirectory, romPath, corePath);
    }

    private static ArgumentException InvalidOption(string option) =>
        BenchmarkRunner.InvalidOption(
            "v1.1",
            "--version <unique-name>, --episodes <positive-count>, --catalog <directory>, --rom <path>, --core <path>.",
            option);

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

    private static void WritePlayback(string path, string version, IReadOnlyList<ReplayEpisode> episodes) =>
        BenchmarkRunner.WritePlaybackHtml(
            path,
            version,
            episodes,
            new BenchmarkRunner.PlaybackTemplate(
                TitleSuffix: " Game Boy Snake playback",
                HeadingSuffix: " — Game Boy Snake",
                DescriptionHtml: $"""
                    <p>Saved visual policy, trained from pixels in SameBoy (160x144 native LCD frames).</p>
                      <p>These are the first {episodes.Count} evaluation episodes from Seed 1, selected before outcomes
                        were known, on held-out apple layouts never seen in training.</p>
                    """,
                CanvasWidth: 160,
                CanvasHeight: 144,
                CanvasDisplayWidth: 480,
                CanvasBackground: "#0f380f",
                CanvasAriaLabel: "Recorded Game Boy Snake frame",
                FrameDelayMs: 120,
                OptionLabelJs: """
                    const endTag = episode.died ? 'Died' : (episode.truncated ? 'Truncated' : 'Done');
                          option.textContent = `Episode ${episode.episode} (layout ${episode.startLayout}): `
                            + `${episode.apples} apple(s) - ${endTag}`;
                    """,
                DecodePixelsJs: """
                    const bytes = atob(frame.rgbRle);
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
                    """,
                StatusLineJs: """
                    const outcome = frameIndex === episode.frames.length - 1
                            ? (episode.died ? ' - DIED' : (episode.truncated ? ' - TRUNCATED' : ''))
                            : '';
                          document.getElementById('status').textContent = `Step ${frame.step}: ${frame.actionName} | `
                            + `Apples: ${frame.apples} | Reward: ${frame.reward.toFixed(3)}${outcome}`;
                    """));
}
