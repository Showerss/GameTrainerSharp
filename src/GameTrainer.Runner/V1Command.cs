using System.Diagnostics;
using GameTrainer.Brain;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Games.GridWorld;
using static TorchSharp.torch;

namespace GameTrainer.Runner;

/// <summary>Runs the bounded, pixel-only GridWorld v1 milestone and writes saved-model evidence.</summary>
public static class V1Command
{
    private const int SeedCount = 5;
    private const int EvaluationEpisodes = 240;
    private const float TargetGoalRate = 0.95f;
    private static readonly HashSet<string> AllowedFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--version",
        "--episodes",
        "--catalog"
    };

    private static readonly BenchmarkRunner.PlaybackTemplate PlaybackTemplate = new(
        TitleSuffix: " playback",
        HeadingSuffix: "",
        DescriptionHtml: """
            <p>Saved visual policy, trained from scratch. Red = agent; green = goal; yellow = both.</p>
              <p>These are the first three evaluation episodes, selected before outcomes were known.</p>
            """,
        CanvasWidth: 20,
        CanvasHeight: 20,
        CanvasDisplayWidth: 360,
        CanvasBackground: "#000",
        CanvasAriaLabel: "Recorded GridWorld frame",
        FrameDelayMs: 200,
        OptionLabelJs: """
            option.textContent = `Episode ${episode.episode}: (${episode.startRow},${episode.startCol}) - `
                    + `${episode.won ? 'Goal' : 'Truncated'}`;
            """,
        DecodePixelsJs: """
            const rgb = atob(frame.rgb);
                  for (let pixel = 0; pixel < 400; pixel++) {
                    for (let channel = 0; channel < 3; channel++)
                      image.data[pixel*4+channel] = rgb.charCodeAt(pixel*3+channel);
                    image.data[pixel*4+3] = 255;
                  }
            """,
        StatusLineJs: """
            const outcome = frameIndex === episode.frames.length - 1
                    ? (episode.won ? ' - GOAL' : ' - TRUNCATED')
                    : '';
                  document.getElementById('status').textContent =
                    `Step ${frame.step}: ${frame.actionName}; reward ${frame.reward}${outcome}`;
            """);

    private sealed record Options(string Version, int Episodes, string CatalogDirectory);
    private sealed record StartResult(int Row, int Col, int Episodes, int Wins);
    private sealed record Evaluation(int Episodes, int Wins, int Truncations, int TotalSteps,
        float MeanReward, float GoalRate, IReadOnlyList<StartResult> Starts);
    private sealed record SeedResult(int Seed, int EnvironmentSeed, int ActionSeed, int EvaluationSeed,
        int EvaluationActionSeed, int BaselineActionSeed, string Version, string CheckpointPath, double TrainingSeconds,
        double EvaluationSeconds, Evaluation Evaluation, Evaluation RandomBaseline);
    private sealed record Report(string Version, string GameId, string Status, bool Passed,
        float TargetGoalRate, float? AggregateGoalRate, float? RandomGoalRate, int RequiredSeeds,
        int EvaluationEpisodesPerSeed, int CpuThreads, string Runtime, TrainingConfig Config,
        IReadOnlyList<SeedResult> Runs, string? Failure = null);
    private sealed record ReplayFrame(int Step, int? Action, string ActionName, float Reward, string Rgb);
    private sealed record ReplayEpisode(int Seed, int EvaluationSeed, int Episode, int StartRow,
        int StartCol, string CheckpointPath, bool Won, bool Truncated, IReadOnlyList<ReplayFrame> Frames);

    /// <summary>
    /// Returns zero for qualification, two for a completed below-target run, or propagates an operational failure.
    /// </summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var options = ParseOptions(args);
        var descriptor = new GridWorldRandomDescriptor();
        using var context = BenchmarkRunner.Reserve(options.CatalogDirectory, options.Version, descriptor.Id, SeedCount);
        var store = context.Store;
        var benchmarkDirectory = context.BenchmarkDirectory;
        var reportPath = context.ReportPath;
        var playbackPath = context.PlaybackPath;
        var config = new TrainingConfig(TotalEpisodes: options.Episodes);
        var results = new List<SeedResult>();
        var replay = new List<ReplayEpisode>();
        var report = new Report(options.Version, descriptor.Id, "Running", false, TargetGoalRate,
            null, null, SeedCount, EvaluationEpisodes, 1,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            config, []);
        BenchmarkRunner.WriteJson(reportPath, report);
        var activeSeed = 0;
        return BenchmarkRunner.RunSingleThreaded(
            options.Version,
            () => activeSeed,
            () =>
            {
                store.RegisterGame(descriptor);
                output.WriteLine($"=== v1: Visual / Scratch / {descriptor.DisplayName} ===");
                output.WriteLine($"Five seeds, {config.TotalEpisodes} training episodes each; target {TargetGoalRate:P0}.");
                output.WriteLine($"Evidence: {benchmarkDirectory}");
                for (var seed = 1; seed <= SeedCount; seed++)
                {
                    activeSeed = seed;
                    var schedule = BenchmarkRunner.SeedSchedule.Create(options.Version, seed);
                    var version = schedule.Version;
                    var checkpointPath = store.GetWeightsPath(descriptor.Id, version);
                    output.WriteLine($"Seed {seed}/{SeedCount}: training from pixels...");
                    manual_seed(seed);
                    var timer = Stopwatch.StartNew();
                    using (var student = new ModularPolicy(descriptor.Spec, TrainingModality.Visual))
                    {
                        new GenerationalPpoTrainer().Train(
                            descriptor.CreateEnvironment(new Random(schedule.EnvironmentSeed)), student,
                            config: config, rng: new Random(schedule.ActionSeed),
                            onMetric: metric =>
                            {
                                store.AppendMetricPoint(descriptor.Id, version, metric);
                                if (metric.Episode % 100 == 0 || metric.Episode == config.TotalEpisodes)
                                    output.WriteLine(
                                        $"  Seed {seed}: episode {metric.Episode}/{config.TotalEpisodes}, " +
                                        $"rollout goals {metric.GoalRate:P1}");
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
                        evaluation = Evaluate(reloaded, schedule.EvaluationSeed, schedule.EvaluationActionSeed,
                            checkpointPath, seed == 1 ? replay : null, seed);
                    }
                    var baseline = Evaluate(null, schedule.EvaluationSeed, schedule.BaselineActionSeed, "", null);
                    results.Add(new SeedResult(
                        seed, schedule.EnvironmentSeed, schedule.ActionSeed, schedule.EvaluationSeed,
                        schedule.EvaluationActionSeed, schedule.BaselineActionSeed,
                        version, checkpointPath, trainingSeconds, timer.Elapsed.TotalSeconds, evaluation, baseline));

                    var (weightsRel, metricsRel, logRel) = CatalogStore.GetRelativeRunPaths(descriptor.Id, version);
                    store.RecordModelVersion(descriptor.Id, new ModelVersionEntry(
                        version, TrainingModality.Visual, GenerationalMode.Scratch, null, DateTimeOffset.UtcNow,
                        evaluation.MeanReward, evaluation.GoalRate, config.TotalEpisodes, weightsRel, metricsRel, logRel));
                    store.AppendLogLine(descriptor.Id, version,
                        $"Saved checkpoint evaluation: {evaluation.Wins}/{EvaluationEpisodes} goals " +
                        $"({evaluation.GoalRate:P2}); evaluation seed {schedule.EvaluationSeed}.");
                    report = report with { Runs = results.ToArray() };
                    BenchmarkRunner.WriteJson(reportPath, report);
                    if (seed == 1)
                        BenchmarkRunner.WritePlaybackHtml(playbackPath, options.Version, replay, PlaybackTemplate);
                    output.WriteLine(
                        $"Seed {seed}: reloaded model {evaluation.GoalRate:P2}, random {baseline.GoalRate:P2}; " +
                        $"training {trainingSeconds:0.0}s.");
                }

                var aggregate = results.Average(result => result.Evaluation.GoalRate);
                var randomRate = results.Average(result => result.RandomBaseline.GoalRate);
                var passed = aggregate >= TargetGoalRate;
                report = report with
                {
                    Status = passed ? "Passed" : "NotQualified",
                    Passed = passed,
                    AggregateGoalRate = aggregate,
                    RandomGoalRate = randomRate
                };
                BenchmarkRunner.WriteJson(reportPath, report);
                output.WriteLine(
                    $"{(passed ? "PASS" : "NOT QUALIFIED")}: five-seed saved-model goal rate {aggregate:P2}; " +
                    $"random {randomRate:P2}.");
                output.WriteLine($"Report: {reportPath}");
                output.WriteLine($"Watch:  {playbackPath}");
                return passed ? 0 : 2;
            },
            failure => BenchmarkRunner.WriteJson(reportPath, report with { Status = "Failed", Failure = failure }),
            error);
    }

    private static Options ParseOptions(string[] args)
    {
        var common = BenchmarkRunner.ParseCommonOptions(args, "v1.0", 2000, AllowedFlags, InvalidOption);
        return new Options(common.Version, common.Episodes, common.CatalogDirectory);
    }

    private static ArgumentException InvalidOption(string option) =>
        BenchmarkRunner.InvalidOption(
            "v1",
            "--version <unique-name>, --episodes <positive-count>, --catalog <directory>.",
            option);

    private static Evaluation Evaluate(ModularPolicy? policy, int evaluationSeed, int actionSeed,
        string checkpointPath, List<ReplayEpisode>? replay, int trainingSeed = 0)
    {
        var starts = new List<(int Row, int Col)>();
        for (var repeat = 0; repeat < 10; repeat++)
        for (var row = 0; row < 5; row++)
        for (var col = 0; col < 5; col++)
            if (row != 2 || col != 2)
                starts.Add((row, col));
        var orderRng = new Random(evaluationSeed);
        for (var index = starts.Count - 1; index > 0; index--)
        {
            var other = orderRng.Next(index + 1);
            (starts[index], starts[other]) = (starts[other], starts[index]);
        }
        var currentStart = starts[0];
        var environment = new GridWorldEnvironment(maxSteps: RandomStartEnvironment.VisionTaskStepCap,
            spawner: _ => new GridState(currentStart.Row, currentStart.Col, 2, 2, 0));
        var actionRng = new Random(actionSeed);
        var winsByStart = new Dictionary<(int Row, int Col), int>();
        var totalReward = 0f;
        var totalSteps = 0;
        var wins = 0;
        for (var episode = 0; episode < starts.Count; episode++)
        {
            currentStart = starts[episode];
            environment.Reset();
            var frames = replay is not null && episode < 3 ? new List<ReplayFrame>() : null;
            frames?.Add(CaptureFrame(environment, null, 0));
            StepOutcome outcome;
            do
            {
                var action = policy is null
                    ? actionRng.Next(environment.Spec.ActionCount)
                    : policy.SampleAction(environment, actionRng).ActionIndex;
                outcome = environment.Step(action);
                totalReward += outcome.Reward;
                totalSteps++;
                frames?.Add(CaptureFrame(environment, action, outcome.Reward));
            } while (!outcome.Done);
            var won = outcome.Terminated;
            if (won)
                wins++;
            winsByStart[currentStart] = winsByStart.GetValueOrDefault(currentStart) + (won ? 1 : 0);
            if (frames is not null)
                replay!.Add(new ReplayEpisode(trainingSeed, evaluationSeed, episode + 1, currentStart.Row,
                    currentStart.Col, checkpointPath, won, outcome.Truncated, frames));
        }
        return new Evaluation(starts.Count, wins, starts.Count - wins, totalSteps,
            totalReward / starts.Count, (float)wins / starts.Count,
            winsByStart.OrderBy(entry => entry.Key.Row).ThenBy(entry => entry.Key.Col)
                .Select(entry => new StartResult(entry.Key.Row, entry.Key.Col, 10, entry.Value)).ToArray());
    }

    private static ReplayFrame CaptureFrame(GridWorldEnvironment environment, int? action, float reward)
    {
        var frame = environment.GetVisualObservation();
        var plane = frame.Width * frame.Height;
        var rgb = new byte[plane * 3];
        for (var pixel = 0; pixel < plane; pixel++)
        for (var channel = 0; channel < 3; channel++)
            rgb[pixel * 3 + channel] = (byte)MathF.Round(frame.Pixels[channel * plane + pixel] * 255);
        return new ReplayFrame(environment.State.Steps, action,
            action is null ? "Start" : environment.Spec.ActionNames[action.Value], reward, Convert.ToBase64String(rgb));
    }
}
