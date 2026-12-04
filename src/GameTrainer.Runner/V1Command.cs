using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private sealed record Options(string Version, int Episodes, string CatalogDirectory);
    private sealed record StartResult(int Row, int Col, int Episodes, int Wins);
    private sealed record Evaluation(int Episodes, int Wins, int Truncations, int TotalSteps,
        float MeanReward, float GoalRate, IReadOnlyList<StartResult> Starts);
    private sealed record SeedPlan(int Seed, int EnvironmentSeed, int ActionSeed, int EvaluationSeed,
        int EvaluationActionSeed, int BaselineActionSeed)
    {
        public static SeedPlan For(int seed) => new(seed, 100 + seed, 200 + seed, 1000 + seed, 3000 + seed, 5000 + seed);
    }

    private sealed record Timings(double TrainingSeconds, double EvaluationSeconds);

    // Plan and Timings are grouped in code but serialized flat to keep report.json's schema stable.
    private sealed record SeedResult(SeedPlan Plan, string Version, string CheckpointPath, Timings Timings,
        Evaluation Evaluation, Evaluation RandomBaseline)
    {
        [JsonIgnore] public SeedPlan Plan { get; init; } = Plan;
        [JsonIgnore] public Timings Timings { get; init; } = Timings;
        public int Seed => Plan.Seed;
        public int EnvironmentSeed => Plan.EnvironmentSeed;
        public int ActionSeed => Plan.ActionSeed;
        public int EvaluationSeed => Plan.EvaluationSeed;
        public int EvaluationActionSeed => Plan.EvaluationActionSeed;
        public int BaselineActionSeed => Plan.BaselineActionSeed;
        public double TrainingSeconds => Timings.TrainingSeconds;
        public double EvaluationSeconds => Timings.EvaluationSeconds;
    }

    private sealed record Protocol(float TargetGoalRate, int RequiredSeeds, int EvaluationEpisodesPerSeed,
        int CpuThreads, string Runtime);

    private sealed record Report(string Version, string GameId, string Status, bool Passed, Protocol Protocol,
        float? AggregateGoalRate, float? RandomGoalRate, TrainingConfig Config,
        IReadOnlyList<SeedResult> Runs, string? Failure = null)
    {
        [JsonIgnore] public Protocol Protocol { get; init; } = Protocol;
        public float TargetGoalRate => Protocol.TargetGoalRate;
        public int RequiredSeeds => Protocol.RequiredSeeds;
        public int EvaluationEpisodesPerSeed => Protocol.EvaluationEpisodesPerSeed;
        public int CpuThreads => Protocol.CpuThreads;
        public string Runtime => Protocol.Runtime;
    }
    private sealed record ReplayFrame(int Step, int? Action, string ActionName, float Reward, string Rgb);
    private sealed record ReplayEpisode(int Seed, int EvaluationSeed, int Episode, int StartRow,
        int StartCol, string CheckpointPath, bool Won, bool Truncated, IReadOnlyList<ReplayFrame> Frames);

    /// <summary>Returns zero for qualification, two for a completed below-target run, or propagates an operational failure.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var options = ParseOptions(args);
        var descriptor = new GridWorldRandomDescriptor();
        var benchmarkDirectory = Path.Combine(options.CatalogDirectory, "benchmarks", options.Version);
        var store = new CatalogStore(options.CatalogDirectory);
        RequireNewEvidence(options, descriptor, store, benchmarkDirectory);

        ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => Directory.CreateDirectory(benchmarkDirectory), ("path", benchmarkDirectory));
        using var reservation = ErrorDiagnostic.Run(ErrorCodes.BenchmarkWriteFailed,
            () => new FileStream(Path.Combine(benchmarkDirectory, "run.lock"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None), ("path", benchmarkDirectory));
        var reportPath = Path.Combine(benchmarkDirectory, "report.json");
        var playbackPath = Path.Combine(benchmarkDirectory, "playback.html");
        var config = new TrainingConfig(TotalEpisodes: options.Episodes);
        var results = new List<SeedResult>();
        var replay = new List<ReplayEpisode>();
        var protocol = new Protocol(TargetGoalRate, SeedCount, EvaluationEpisodes, 1,
            System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        var report = new Report(options.Version, descriptor.Id, "Running", false, protocol, null, null, config, []);
        WriteReport(reportPath, report);
        var originalThreads = get_num_threads();
        var activeSeed = 0;
        try
        {
            set_num_threads(1);
            store.RegisterGame(descriptor);
            output.WriteLine($"=== v1: Visual / Scratch / {descriptor.DisplayName} ===");
            output.WriteLine($"Five seeds, {config.TotalEpisodes} training episodes each; target {TargetGoalRate:P0}.");
            output.WriteLine($"Evidence: {benchmarkDirectory}");
            for (var seed = 1; seed <= SeedCount; seed++)
            {
                activeSeed = seed;
                results.Add(RunSeed(seed, options, descriptor, config, store, output, replay));
                report = report with { Runs = results.ToArray() };
                WriteReport(reportPath, report);
                if (seed == 1)
                    WritePlayback(playbackPath, options.Version, replay);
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
            WriteReport(reportPath, report);
            output.WriteLine($"{(passed ? "PASS" : "NOT QUALIFIED")}: five-seed saved-model goal rate {aggregate:P2}; random {randomRate:P2}.");
            output.WriteLine($"Report: {reportPath}");
            output.WriteLine($"Watch:  {playbackPath}");
            return passed ? 0 : 2;
        }
        catch (Exception exception) when (ErrorDiagnostic.AnnotateOperational(exception, null,
            ("benchmarkVersion", options.Version), ("trainingSeed", activeSeed)))
        {
            WriteFailureReport(reportPath, report, exception, error);
            throw;
        }
        finally
        {
            set_num_threads(originalThreads);
        }
    }

    private static void RequireNewEvidence(Options options, IGameDescriptor descriptor, CatalogStore store,
        string benchmarkDirectory)
    {
        RequireAbsent(benchmarkDirectory);
        for (var seed = 1; seed <= SeedCount; seed++)
            RequireAbsent(Path.Combine(options.CatalogDirectory, "runs", descriptor.Id, $"{options.Version}-seed-{seed}"));

        var existing = store.GetGame(descriptor.Id);
        for (var seed = 1; seed <= SeedCount; seed++)
        {
            if (existing?.Versions.Any(version =>
                    string.Equals(version.Version, $"{options.Version}-seed-{seed}", StringComparison.OrdinalIgnoreCase)) == true)
                throw AlreadyExists($"{options.Version}-seed-{seed}");
        }
    }

    private static void WriteFailureReport(string reportPath, Report report, Exception exception, TextWriter error)
    {
        try
        {
            WriteReport(reportPath, report with { Status = "Failed", Failure = ErrorDiagnostic.Format(exception) });
        }
        catch (Exception reportException) when (ErrorDiagnostic.IsOperational(reportException))
        {
            error.WriteLine(ErrorDiagnostic.Format(reportException));
        }
    }

    private static SeedResult RunSeed(int seed, Options options, IGameDescriptor descriptor, TrainingConfig config,
        CatalogStore store, TextWriter output, List<ReplayEpisode> replay)
    {
        var version = $"{options.Version}-seed-{seed}";
        var plan = SeedPlan.For(seed);
        var checkpointPath = store.GetWeightsPath(descriptor.Id, version);
        output.WriteLine($"Seed {seed}/{SeedCount}: training from pixels...");
        manual_seed(seed);
        var timer = Stopwatch.StartNew();
        TrainAndSave(descriptor, config, store, output, seed, version, plan, checkpointPath);
        var trainingSeconds = timer.Elapsed.TotalSeconds;
        timer.Restart();
        Evaluation evaluation;
        using (var reloaded = new ModularPolicy(descriptor.Spec, TrainingModality.Visual))
        {
            reloaded.LoadWeights(checkpointPath);
            reloaded.eval();
            evaluation = Evaluate(reloaded, plan.EvaluationSeed, plan.EvaluationActionSeed, checkpointPath,
                seed == 1 ? replay : null, seed);
        }
        var baseline = Evaluate(null, plan.EvaluationSeed, plan.BaselineActionSeed, "", null);
        var result = new SeedResult(plan, version, checkpointPath,
            new Timings(trainingSeconds, timer.Elapsed.TotalSeconds), evaluation, baseline);

        var (weightsRel, metricsRel, logRel) = CatalogStore.GetRelativeRunPaths(descriptor.Id, version);
        store.RecordModelVersion(descriptor.Id, new ModelVersionEntry(
            version, TrainingModality.Visual, GenerationalMode.Scratch, null, DateTimeOffset.UtcNow,
            evaluation.MeanReward, evaluation.GoalRate, config.TotalEpisodes, weightsRel, metricsRel, logRel));
        store.AppendLogLine(descriptor.Id, version,
            $"Saved checkpoint evaluation: {evaluation.Wins}/{EvaluationEpisodes} goals ({evaluation.GoalRate:P2}); evaluation seed {plan.EvaluationSeed}.");
        output.WriteLine($"Seed {seed}: reloaded model {evaluation.GoalRate:P2}, random {baseline.GoalRate:P2}; training {trainingSeconds:0.0}s.");
        return result;
    }

    private static void TrainAndSave(IGameDescriptor descriptor, TrainingConfig config, CatalogStore store,
        TextWriter output, int seed, string version, SeedPlan plan, string checkpointPath)
    {
        using var student = new ModularPolicy(descriptor.Spec, TrainingModality.Visual);
        new GenerationalPpoTrainer().Train(
            descriptor.CreateEnvironment(new Random(plan.EnvironmentSeed)), student,
            config: config, rng: new Random(plan.ActionSeed),
            onMetric: metric =>
            {
                store.AppendMetricPoint(descriptor.Id, version, metric);
                if (metric.Episode % 100 == 0 || metric.Episode == config.TotalEpisodes)
                    output.WriteLine($"  Seed {seed}: episode {metric.Episode}/{config.TotalEpisodes}, rollout goals {metric.GoalRate:P1}");
            },
            onLog: line => store.AppendLogLine(descriptor.Id, version, line));
        student.SaveWeights(checkpointPath);
    }

    private static Options ParseOptions(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index += 2)
        {
            var flag = args[index];
            if (flag is not ("--version" or "--episodes" or "--catalog") ||
                index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(flag, args[index + 1]))
                throw InvalidOption(flag);
        }
        var version = values.GetValueOrDefault("--version", "v1.0");
        if (!Regex.IsMatch(version, @"\A[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?\z"))
            throw InvalidOption("--version");
        var episodes = 2000;
        if (values.TryGetValue("--episodes", out var value) && (!int.TryParse(value, out episodes) || episodes <= 0))
            throw InvalidOption("--episodes");
        if (values.TryGetValue("--catalog", out var catalog) && string.IsNullOrWhiteSpace(catalog))
            throw InvalidOption("--catalog");
        var directory = ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => Path.GetFullPath(catalog ?? CatalogStore.ResolveDefaultRootDirectory()), ("path", catalog));
        return new Options(version, episodes, directory);
    }

    private static ArgumentException InvalidOption(string option) =>
        ErrorDiagnostic.Annotate(new ArgumentException(
            $"Invalid v1 option '{option}'. Use --version <unique-name>, --episodes <positive-count>, --catalog <directory>."),
            ErrorCodes.CliInvalidOption, ("option", option));

    private static InvalidOperationException AlreadyExists(string path) =>
        ErrorDiagnostic.Annotate(new InvalidOperationException(
            $"Benchmark or model run already exists: '{path}'. Choose a new --version; existing evidence is never overwritten."),
            ErrorCodes.BenchmarkAlreadyExists, ("path", path));

    private static void RequireAbsent(string path)
    {
        try
        {
            File.GetAttributes(path);
        }
        catch (Exception exception) when (ErrorDiagnostic.IsMissingPath(exception))
        {
            return;
        }
        throw AlreadyExists(path);
    }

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
              <title>GameTrainerSharp - {{title}} playback</title>
              <style>
                body { font: 16px system-ui,sans-serif; background:#d4d0c8; color:#111; max-width:760px; margin:32px auto; padding:16px; }
                canvas { width:360px; max-width:100%; height:auto; image-rendering:pixelated; background:#000; border:3px inset #eee; }
                button,select { font:inherit; margin:8px 8px 8px 0; padding:6px 12px; }
                #identity { overflow-wrap:anywhere; font-size:13px; } #status { font-weight:bold; }
              </style>
            </head>
            <body>
              <h1>GameTrainerSharp {{title}}</h1>
              <p>Saved visual policy, trained from scratch. Red = agent; green = goal; yellow = both.</p>
              <p>These are the first three evaluation episodes, selected before outcomes were known.</p>
              <select id="episode" aria-label="Episode"></select><br>
              <canvas id="board" width="20" height="20" aria-label="Recorded GridWorld frame"></canvas><br>
              <button id="play">Play</button><button id="restart">Replay</button>
              <p id="status"></p><p id="identity"></p>
              <script id="replay-data" type="application/json">{{data}}</script>
              <script>
                const episodes = JSON.parse(document.getElementById('replay-data').textContent);
                const selector = document.getElementById('episode');
                const canvas = document.getElementById('board'), context = canvas.getContext('2d');
                const play = document.getElementById('play');
                let frameIndex = 0, timer = null;
                episodes.forEach((episode,index) => {
                  const option = document.createElement('option');
                  option.value = index;
                  option.textContent = `Episode ${episode.episode}: (${episode.startRow},${episode.startCol}) - ${episode.won ? 'Goal' : 'Truncated'}`;
                  selector.appendChild(option);
                });
                function stop() { clearTimeout(timer); timer = null; play.textContent = 'Play'; }
                function draw() {
                  const episode = episodes[Number(selector.value)], frame = episode.frames[frameIndex];
                  const rgb = atob(frame.rgb), image = context.createImageData(20,20);
                  for (let pixel = 0; pixel < 400; pixel++) {
                    for (let channel = 0; channel < 3; channel++) image.data[pixel*4+channel] = rgb.charCodeAt(pixel*3+channel);
                    image.data[pixel*4+3] = 255;
                  }
                  context.putImageData(image,0,0);
                  const outcome = frameIndex === episode.frames.length-1 ? (episode.won ? ' - GOAL' : ' - TRUNCATED') : '';
                  document.getElementById('status').textContent = `Step ${frame.step}: ${frame.actionName}; reward ${frame.reward}${outcome}`;
                  document.getElementById('identity').textContent = `Training seed ${episode.seed}; evaluation seed ${episode.evaluationSeed}; checkpoint: ${episode.checkpointPath}`;
                }
                function advance() {
                  const episode = episodes[Number(selector.value)];
                  if (frameIndex < episode.frames.length-1) { frameIndex++; draw(); timer = setTimeout(advance,200); }
                  else stop();
                }
                play.onclick = () => {
                  if (timer !== null) { stop(); return; }
                  if (frameIndex === episodes[Number(selector.value)].frames.length-1) frameIndex = 0;
                  draw(); play.textContent = 'Pause'; timer = setTimeout(advance,200);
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
