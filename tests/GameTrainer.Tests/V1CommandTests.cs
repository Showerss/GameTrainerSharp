using System.Text.Json;
using System.Text.RegularExpressions;
using GameTrainer.Brain;
using GameTrainer.Core.Catalog;
using GameTrainer.Games.GridWorld;
using GameTrainer.Gui;
using GameTrainer.Runner;

namespace GameTrainer.Tests;

[CollectionDefinition("Visual milestone", DisableParallelization = true)]
public class VisualMilestoneCollection;

[Collection("Visual milestone")]
public class V1CommandTests
{
    [Fact]
    public void Short_visual_run_saves_five_checkpoints_and_reports_unqualified_results_honestly()
    {
        WithDirectory(directory =>
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var result = RunnerCommand.Run(
                ["v1", "--version", "smoke", "--episodes", "1", "--catalog", directory], output, error);

            Assert.Equal(2, result);
            Assert.Empty(error.ToString());
            using var report = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(directory, "benchmarks", "smoke", "report.json")));
            var root = report.RootElement;
            Assert.False(root.GetProperty("passed").GetBoolean());
            var runs = root.GetProperty("runs").EnumerateArray().ToArray();
            Assert.Equal(5, runs.Length);
            Assert.Equal(new[] { 1, 2, 3, 4, 5 }, runs.Select(run => run.GetProperty("seed").GetInt32()));
            foreach (var run in runs)
            {
                var evaluation = run.GetProperty("evaluation");
                Assert.Equal(240, evaluation.GetProperty("episodes").GetInt32());
                Assert.Equal(240, evaluation.GetProperty("wins").GetInt32()
                    + evaluation.GetProperty("truncations").GetInt32());
                var starts = evaluation.GetProperty("starts").EnumerateArray().ToArray();
                Assert.Equal(24, starts.Length);
                Assert.All(starts, start =>
                {
                    Assert.Equal(10, start.GetProperty("episodes").GetInt32());
                    Assert.False(start.GetProperty("row").GetInt32() == 2
                        && start.GetProperty("col").GetInt32() == 2);
                });
                using var reloaded = new ModularPolicy(GridWorldEnvironment.DefaultSpec, TrainingModality.Visual);
                reloaded.LoadWeights(run.GetProperty("checkpointPath").GetString()!);
                var environment = new GridWorldRandomDescriptor().CreateEnvironment(new Random(123));
                environment.Reset();
                Assert.All(
                    reloaded.GetActionProbabilities(environment),
                    probability => Assert.True(float.IsFinite(probability)));
            }

            var store = new CatalogStore(directory);
            Assert.Equal(5, store.GetGame("gridworld-random")!.Versions.Count);
            Assert.All(store.GetGame("gridworld-random")!.Versions, version =>
            {
                Assert.Equal(TrainingModality.Visual, version.Modality);
                Assert.Equal(GenerationalMode.Scratch, version.Mode);
                Assert.Null(version.ParentVersion);
            });
            var dashboard = new DashboardViewModel(store);
            Assert.Equal(5, dashboard.ModelVersions.Count);
            Assert.Single(dashboard.SelectedVersionMetrics);
            Assert.Contains("Saved checkpoint evaluation:", dashboard.SelectedVersionTrainingLog);
            var playback = File.ReadAllText(Path.Combine(directory, "benchmarks", "smoke", "playback.html"));
            Assert.Contains("application/json", playback);
            Assert.DoesNotContain("https://", playback);
            Assert.DoesNotContain("http://", playback);
            using var replay = JsonDocument.Parse(
                Regex.Match(playback, """<script id="replay-data" type="application/json">(.*?)</script>""",
                    RegexOptions.Singleline).Groups[1].Value);
            Assert.Equal(3, replay.RootElement.GetArrayLength());
            Assert.True(runs[0].TryGetProperty("evaluationActionSeed", out var actionSeed));
            var actionRng = new Random(actionSeed.GetInt32());
            using var savedPolicy = new ModularPolicy(GridWorldEnvironment.DefaultSpec, TrainingModality.Visual);
            savedPolicy.LoadWeights(runs[0].GetProperty("checkpointPath").GetString()!);
            foreach (var episode in replay.RootElement.EnumerateArray())
            {
                Assert.Equal(1, episode.GetProperty("seed").GetInt32());
                var row = episode.GetProperty("startRow").GetInt32();
                var col = episode.GetProperty("startCol").GetInt32();
                var environment = new GridWorldEnvironment(maxSteps: 25,
                    spawner: _ => new GridState(row, col, 2, 2, 0));
                environment.Reset();
                var frames = episode.GetProperty("frames").EnumerateArray().ToArray();
                Assert.InRange(frames.Length, 2, 26);
                Assert.Equal(JsonValueKind.Null, frames[0].GetProperty("action").ValueKind);
                for (var index = 0; index < frames.Length; index++)
                {
                    var frame = frames[index];
                    if (index > 0)
                    {
                        var chosen = savedPolicy.SampleAction(environment, actionRng).ActionIndex;
                        Assert.Equal(chosen, frame.GetProperty("action").GetInt32());
                        environment.Step(chosen);
                    }
                    var rgb = Convert.FromBase64String(frame.GetProperty("rgb").GetString()!);
                    Assert.Equal(1200, rgb.Length);
                    Assert.Equal(255, rgb[(environment.State.Row * 4 * 20 + environment.State.Col * 4) * 3]);
                    Assert.Equal(255, rgb[(8 * 20 + 8) * 3 + 1]);
                    Assert.Equal(index, frame.GetProperty("step").GetInt32());
                }
                Assert.Equal(environment.State.AtGoal, episode.GetProperty("won").GetBoolean());
            }
            Assert.DoesNotContain("PASS:", output.ToString());
            Assert.Contains("NOT QUALIFIED", output.ToString());
        });
    }

    [Fact]
    public void Existing_benchmark_is_rejected_without_touching_its_report_or_starting_training()
    {
        WithDirectory(directory =>
        {
            var benchmark = Path.Combine(directory, "benchmarks", "existing");
            Directory.CreateDirectory(benchmark);
            var report = Path.Combine(benchmark, "report.json");
            File.WriteAllText(report, "preserve this evidence");
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(1, RunnerCommand.Run(
                ["v1", "--version", "existing", "--episodes", "1", "--catalog", directory], output, error));

            Assert.Equal("preserve this evidence", File.ReadAllText(report));
            Assert.False(Directory.Exists(Path.Combine(directory, "runs")));
            Assert.False(File.Exists(Path.Combine(directory, "catalog.json")));
            Assert.Contains("already exists", error.ToString());
        });
    }

    [Fact]
    public void Collision_in_the_last_seed_is_detected_before_creating_the_first_seed()
    {
        WithDirectory(directory =>
        {
            var occupied = Path.Combine(directory, "runs", "gridworld-random", "existing-seed-5");
            Directory.CreateDirectory(occupied);
            var marker = Path.Combine(occupied, "model.pt");
            File.WriteAllText(marker, "old model");
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(1, RunnerCommand.Run(
                ["v1", "--version", "existing", "--episodes", "1", "--catalog", directory], output, error));

            Assert.Equal("old model", File.ReadAllText(marker));
            Assert.False(Directory.Exists(Path.Combine(directory, "runs", "gridworld-random", "existing-seed-1")));
            Assert.False(Directory.Exists(Path.Combine(directory, "benchmarks")));
            Assert.False(File.Exists(Path.Combine(directory, "catalog.json")));
        });
    }

    [Theory]
    [InlineData("--version", "../escape")]
    [InlineData("--unknown", "value")]
    public void Invalid_v1_options_are_rejected_before_any_catalog_is_created(string option, string value)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"v1-test-{Guid.NewGuid():N}");
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            Assert.Equal(1, RunnerCommand.Run(
                ["v1", "--episodes", "1", "--catalog", directory, option, value], output, error));
            Assert.False(Directory.Exists(directory));
            Assert.Contains("CLI_INVALID_OPTION", error.ToString());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void WithDirectory(Action<string> action)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"v1-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
