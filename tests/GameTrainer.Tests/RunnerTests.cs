using GameTrainer.Core.Diagnostics;
using GameTrainer.Core.Catalog;
using GameTrainer.Games.GridWorld;
using GameTrainer.Runner;

namespace GameTrainer.Tests;

public class RunnerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Terminal_save_failure_is_reported_once_and_log_failure_is_separate(bool blockLog)
    {
        WithDirectory(directory =>
        {
            var store = new CatalogStore(directory);
            var weightsPath = store.GetWeightsPath("gridworld", "child");
            Directory.CreateDirectory(weightsPath);
            using var output = new CallbackWriter();
            using var error = new StringWriter();
            FileStream? logLock = null;
            try
            {
                output.AfterLine = line =>
                {
                    if (blockLog && line?.Contains("Finished training:") == true)
                        logLock = new FileStream(store.GetLogPath("gridworld", "child"),
                            FileMode.Open, FileAccess.Read, FileShare.None);
                };

                var result = RunnerCommand.Run(
                    ["--catalog", directory, "--version", "child", "--episodes", "1"], output, error);

                Assert.Equal(1, result);
                Assert.Equal(1, Count(error.ToString(), $"[{ErrorCodes.ModelSaveFailed}]"));
                Assert.Equal(blockLog ? 1 : 0, Count(error.ToString(), $"[{ErrorCodes.LogWriteFailed}]"));
                Assert.DoesNotContain("Saved model", output.ToString());
                Assert.Empty(store.GetGame("gridworld")!.Versions);
            }
            finally
            {
                logLock?.Dispose();
            }

            var log = store.ReadTrainingLog("gridworld", "child");
            Assert.Equal(blockLog ? 0 : 1, Count(log, $"[{ErrorCodes.ModelSaveFailed}]"));
            Assert.DoesNotContain($"[{ErrorCodes.LogWriteFailed}]", log);
        });
    }

    [Fact]
    public void Failure_to_initialize_log_is_reported_once_without_recursive_logging()
    {
        WithDirectory(directory =>
        {
            var store = new CatalogStore(directory);
            Directory.CreateDirectory(store.GetLogPath("gridworld", "child"));
            using var output = new StringWriter();
            using var error = new StringWriter();

            var result = RunnerCommand.Run(
                ["--catalog", directory, "--version", "child", "--episodes", "1"], output, error);

            Assert.Equal(1, result);
            Assert.Equal(1, Count(error.ToString(), $"[{ErrorCodes.LogWriteFailed}]"));
            Assert.DoesNotContain("Finished training", output.ToString());
            Assert.DoesNotContain("Saved model", output.ToString());
            Assert.Empty(store.GetGame("gridworld")!.Versions);
        });
    }

    [Theory]
    [InlineData("baseline", "GridWorld (fixed start)")]
    [InlineData("gridworld-vision", "GridWorld (random start, 25-step cap)")]
    public void Baseline_commands_preserve_success_output(string command, string label)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, RunnerCommand.Run([command], output, error));
        Assert.Empty(error.ToString());
        Assert.StartsWith($"{label}: 1000 episodes, random policy{Environment.NewLine}", output.ToString());
        Assert.Contains("  mean reward : ", output.ToString());
        Assert.Contains("  goal rate   : ", output.ToString());
    }

    [Fact]
    public void Valid_training_saves_model_and_retains_success_output_without_diagnostics()
    {
        WithDirectory(directory =>
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(0, RunnerCommand.Run(
                ["--catalog", directory, "--version", "child", "--episodes", "1"], output, error));

            Assert.Empty(error.ToString());
            Assert.Contains("  Episodes : 1", output.ToString());
            Assert.Contains("Finished training:", output.ToString());
            Assert.Contains("Saved model 'child' -> ", output.ToString());
            var store = new CatalogStore(directory);
            Assert.Single(store.GetGame("gridworld")!.Versions);
            Assert.True(File.Exists(store.GetWeightsPath("gridworld", "child")));
        });
    }

    [Theory]
    [InlineData("--game", "unknown-game", ErrorCodes.CliUnknownGame)]
    [InlineData("--mode", "Coach", ErrorCodes.ModelParentNotFound)]
    [InlineData("--mode", "CoachAndCopyHead", ErrorCodes.ModelParentNotFound)]
    public void Invalid_game_or_required_parent_is_reported_before_store_creation(
        string option, string value, string code)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"runner-test-{Guid.NewGuid():N}");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var result = RunnerCommand.Run(["--catalog", directory, option, value], output, error);

        Assert.Equal(1, result);
        Assert.Equal(1, Count(error.ToString(), $"[{code}]"));
        Assert.Empty(output.ToString());
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void Missing_parent_does_not_register_game_or_initialize_run()
    {
        WithDirectory(directory =>
        {
            using var output = new StringWriter();
            using var error = new StringWriter();

            var result = RunnerCommand.Run(
                ["--catalog", directory, "--parent", "missing"], output, error);

            Assert.Equal(1, result);
            Assert.Equal(1, Count(error.ToString(), $"[{ErrorCodes.ModelParentNotFound}]"));
            Assert.Empty(output.ToString());
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        });
    }

    [Theory]
    [InlineData(false, ErrorCodes.ModelParentWeightsNotFound)]
    [InlineData(true, ErrorCodes.ModelLoadFailed)]
    public void Missing_or_corrupt_parent_checkpoint_is_reported_before_training(bool corrupt, string code)
    {
        WithDirectory(directory =>
        {
            var store = new CatalogStore(directory);
            RegisterParent(store);
            if (corrupt) File.WriteAllText(store.GetWeightsPath("gridworld", "parent"), "not a checkpoint");
            var before = File.ReadAllText(store.CatalogFilePath);
            using var output = new StringWriter();
            using var error = new StringWriter();

            var result = RunnerCommand.Run(
                ["--catalog", directory, "--parent", "parent", "--version", "child"], output, error);

            Assert.Equal(1, result);
            Assert.Equal(1, Count(error.ToString(), $"[{code}]"));
            Assert.Contains("parent", error.ToString());
            Assert.Empty(output.ToString());
            Assert.Equal(before, File.ReadAllText(store.CatalogFilePath));
            Assert.False(Directory.Exists(Path.Combine(directory, "runs", "gridworld", "child")));
            if (!corrupt) Assert.False(Directory.Exists(Path.Combine(directory, "runs")));
        });
    }

    [Fact]
    public void Parent_checkpoint_directory_is_a_load_failure_not_a_missing_file()
    {
        WithDirectory(directory =>
        {
            var store = new CatalogStore(directory);
            RegisterParent(store);
            Directory.CreateDirectory(store.GetWeightsPath("gridworld", "parent"));
            using var output = new StringWriter();
            using var error = new StringWriter();

            Assert.Equal(1, RunnerCommand.Run(
                ["--catalog", directory, "--parent", "parent", "--version", "child"], output, error));

            Assert.Contains("[MODEL_LOAD_FAILED]", error.ToString());
            Assert.DoesNotContain("[MODEL_PARENT_WEIGHTS_NOT_FOUND]", error.ToString());
            Assert.Empty(output.ToString());
            Assert.False(Directory.Exists(Path.Combine(directory, "runs", "gridworld", "child")));
        });
    }

    [Theory]
    [InlineData("--episodes")]
    [InlineData("--episodes", "banana")]
    [InlineData("--episodes", "2147483648")]
    [InlineData("--episodes", "0")]
    [InlineData("--episodes", "-1")]
    [InlineData("--episodes", "--mode", "Scratch")]
    [InlineData("--modality", "invalid")]
    [InlineData("--modality", "99")]
    [InlineData("--mode", "invalid")]
    [InlineData("--mode", "99")]
    public void Invalid_options_report_once_without_catalog_or_training_side_effects(params string[] invalidArgs)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"runner-test-{Guid.NewGuid():N}");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var result = RunnerCommand.Run(["--catalog", directory, .. invalidArgs], output, error);

        Assert.Equal(1, result);
        Assert.Equal(1, Count(error.ToString(), $"[{ErrorCodes.CliInvalidOption}]"));
        Assert.Contains(invalidArgs[0], error.ToString());
        Assert.Empty(output.ToString());
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void Omitted_episodes_remains_120_and_valid_enum_names_are_case_insensitive()
    {
        var options = RunnerCommand.ParseOptions(["--modality", "vector", "--mode", "scratch"]);
        Assert.Equal(120, options.Episodes);
    }

    private static int Count(string text, string value) =>
        text.Split(value, StringSplitOptions.None).Length - 1;

    private static void WithDirectory(Action<string> action)
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"runner-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void RegisterParent(CatalogStore store)
    {
        store.RegisterGame(BuiltInGames.FindById("gridworld")!);
        var (weights, metrics, log) = CatalogStore.GetRelativeRunPaths("gridworld", "parent");
        store.RecordModelVersion("gridworld", new ModelVersionEntry(
            "parent", TrainingModality.Vector, GenerationalMode.Scratch, null,
            DateTimeOffset.UtcNow, 1f, 1f, 1, weights, metrics, log));
    }

    private sealed class CallbackWriter : StringWriter
    {
        public Action<string?>? AfterLine { get; set; }
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            AfterLine?.Invoke(value);
        }
    }
}
