using System.Diagnostics;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Games.GridWorld;
using GameTrainer.Gui;

namespace GameTrainer.Tests;

public class DashboardViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public DashboardViewModelTests()
    {
        _tempDir = Path.Combine(Directory.GetCurrentDirectory(), $"GameTrainerDashboardTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void AddSelectedGame_registers_discovered_descriptor_and_updates_sidebar()
    {
        var store = new CatalogStore(_tempDir);
        var vm = new DashboardViewModel(store, BuiltInGames.All);

        Assert.Empty(vm.Games);
        Assert.Equal(BuiltInGames.All.Count, vm.UnregisteredDescriptors.Count);
        Assert.True(vm.CanAddGame);

        var added = vm.AddSelectedGame();
        Assert.NotNull(added);
        Assert.Single(vm.Games);
        Assert.Equal(added!.GameId, vm.SelectedGame!.GameId);
        Assert.Equal(BuiltInGames.All.Count - 1, vm.UnregisteredDescriptors.Count);
    }

    [Fact]
    public void Selecting_coached_model_version_loads_lineage_parent_metrics_and_logs()
    {
        var store = new CatalogStore(_tempDir);
        store.RegisterGame(new GridWorldFixedDescriptor());

        var t1 = new DateTimeOffset(2026, 11, 7, 10, 0, 0, TimeSpan.Zero);
        var (w1, m1, l1) = CatalogStore.GetRelativeRunPaths("gridworld", "v1.0");
        store.AppendMetricPoint("gridworld", "v1.0", new EpisodeMetricPoint(20, 0.70f, 0.90f, 0.0f, t1));
        store.AppendLogLine("gridworld", "v1.0", "Parent v1.0 completed.");
        store.RecordModelVersion("gridworld", new ModelVersionEntry(
            "v1.0",
            TrainingModality.Vector,
            GenerationalMode.Scratch,
            ParentVersion: null,
            UpdatedAt: t1,
            FinalMeanReward: 0.70f,
            FinalGoalRate: 0.90f,
            TotalEpisodes: 20,
            WeightsRelativePath: w1,
            MetricsRelativePath: m1,
            LogRelativePath: l1));

        var t2 = t1.AddHours(1);
        var (w2, m2, l2) = CatalogStore.GetRelativeRunPaths("gridworld", "v2.0");
        store.AppendMetricPoint("gridworld", "v2.0", new EpisodeMetricPoint(20, 0.91f, 1.00f, 0.5f, t2));
        store.AppendLogLine("gridworld", "v2.0", "Child v2.0 coached by v1.0 completed.");
        store.RecordModelVersion("gridworld", new ModelVersionEntry(
            "v2.0",
            TrainingModality.Visual,
            GenerationalMode.CoachAndCopyHead,
            ParentVersion: "v1.0",
            UpdatedAt: t2,
            FinalMeanReward: 0.91f,
            FinalGoalRate: 1.00f,
            TotalEpisodes: 20,
            WeightsRelativePath: w2,
            MetricsRelativePath: m2,
            LogRelativePath: l2));

        var vm = new DashboardViewModel(store, BuiltInGames.All);

        Assert.Single(vm.Games);
        Assert.Equal(2, vm.ModelVersions.Count);

        // Newest version (v2.0) is selected by default
        Assert.Equal("v2.0", vm.SelectedModelVersion!.Version);
        Assert.Equal("v1.0", vm.SelectedModelVersion.TaughtByDisplay);
        Assert.Single(vm.SelectedVersionMetrics);
        Assert.Single(vm.ParentVersionMetrics);
        Assert.Contains("Child v2.0 coached by v1.0 completed.", vm.SelectedVersionTrainingLog);
    }

    [Fact]
    public void Registration_write_failure_reports_code_without_success_or_state_changes()
    {
        var catalog = new CatalogStore(_tempDir);
        var store = new FailingCatalogStore(catalog);
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var descriptor = vm.SelectedDescriptorToAdd;
        store.RegistrationFailure = ErrorDiagnostic.Annotate(
            new IOException("Catalog write failed."), ErrorCodes.CatalogWriteFailed);

        Assert.Null(vm.AddSelectedGame());

        Assert.Empty(catalog.GetGames());
        Assert.Empty(vm.Games);
        Assert.Same(descriptor, vm.SelectedDescriptorToAdd);
        Assert.Contains(ErrorCodes.CatalogWriteFailed, vm.StatusMessage);
        Assert.Contains(descriptor!.Id, vm.StatusMessage);
        Assert.DoesNotContain("Registered game", vm.StatusMessage);
    }

    [Fact]
    public void Refresh_catalog_failure_retains_loaded_selection_and_artifacts()
    {
        var store = CreateStoreWithRun();
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var game = vm.SelectedGame;
        var version = vm.SelectedModelVersion;
        var metrics = vm.SelectedVersionMetrics;
        var log = vm.SelectedVersionTrainingLog;
        File.WriteAllText(store.CatalogFilePath, "{broken");

        vm.Refresh();

        Assert.Same(game, vm.SelectedGame);
        Assert.Same(game, Assert.Single(vm.Games));
        Assert.Same(version, Assert.Single(vm.ModelVersions));
        Assert.Same(metrics, vm.SelectedVersionMetrics);
        Assert.Equal(log, vm.SelectedVersionTrainingLog);
        Assert.Contains(ErrorCodes.CatalogReadFailed, vm.StatusMessage);
        Assert.Contains("gridworld", vm.StatusMessage);
        Assert.Contains("v1.0", vm.StatusMessage);
        Assert.DoesNotContain("Catalog loaded", vm.StatusMessage);
    }

    [Theory]
    [InlineData("metrics")]
    [InlineData("parent")]
    [InlineData("log")]
    public void Failed_version_selection_retains_all_previous_artifacts_and_traces_original_details(string artifact)
    {
        var store = CreateStoreWithRun();
        RecordRun(store, "gridworld", "v2.0", 2, parent: "v1.0");
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var previous = vm.SelectedModelVersion;
        var metrics = vm.SelectedVersionMetrics;
        var parentMetrics = vm.ParentVersionMetrics;
        var log = vm.SelectedVersionTrainingLog;
        var target = vm.ModelVersions.Single(v => v.Version == "v1.0");
        FileStream? lockedLog = null;
        if (artifact == "log")
            lockedLog = new FileStream(
                store.GetLogPath("gridworld", "v1.0"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        else
        {
            if (artifact == "parent")
            {
                RecordRun(store, "gridworld", "v0.0", 0);
                RecordRun(store, "gridworld", "v1.0", 1, parent: "v0.0");
                vm.Refresh();
                target = vm.ModelVersions.Single(v => v.Version == "v1.0");
                previous = vm.SelectedModelVersion;
                metrics = vm.SelectedVersionMetrics;
                parentMetrics = vm.ParentVersionMetrics;
                log = vm.SelectedVersionTrainingLog;
            }
            File.AppendAllText(store.GetMetricsPath("gridworld", artifact == "parent" ? "v0.0" : "v1.0"), "\n{broken");
        }
        using var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(trace);
        Trace.Listeners.Add(listener);
        var selectionNotifications = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.SelectedModelVersion))
            {
                selectionNotifications++;
                Assert.Same(previous, vm.SelectedModelVersion);
            }
        };
        try
        {
            vm.SelectedModelVersion = target;

            Assert.Same(previous, vm.SelectedModelVersion);
            Assert.Same(metrics, vm.SelectedVersionMetrics);
            Assert.Same(parentMetrics, vm.ParentVersionMetrics);
            Assert.Equal(log, vm.SelectedVersionTrainingLog);
            Assert.Equal(1, selectionNotifications);
            var code = artifact == "log" ? ErrorCodes.LogReadFailed : ErrorCodes.MetricsParseFailed;
            Assert.Contains(code, vm.StatusMessage);
            Assert.Contains("gridworld", vm.StatusMessage);
            Assert.Contains("v1.0", vm.StatusMessage);
            Assert.Contains("failed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(code, trace.ToString());
            Assert.Contains(nameof(CatalogStore), trace.ToString());
        }
        finally
        {
            Trace.Listeners.Remove(listener);
            lockedLog?.Dispose();
        }
    }

    [Fact]
    public void Failed_game_selection_preserves_previous_game_and_version_rows()
    {
        var store = CreateStoreWithRun();
        store.RegisterGame(new GridWorldRandomDescriptor());
        RecordRun(store, "gridworld-random", "v9.0", 9);
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var game = vm.SelectedGame;
        var version = vm.SelectedModelVersion;
        var metrics = vm.SelectedVersionMetrics;
        File.WriteAllText(store.GetMetricsPath("gridworld-random", "v9.0"), "{broken");

        vm.SelectedGame = vm.Games.Single(g => g.GameId == "gridworld-random");

        Assert.Same(game, vm.SelectedGame);
        Assert.Same(version, vm.SelectedModelVersion);
        Assert.Same(version, Assert.Single(vm.ModelVersions));
        Assert.Same(metrics, vm.SelectedVersionMetrics);
        Assert.Contains(ErrorCodes.MetricsParseFailed, vm.StatusMessage);
        Assert.Contains("gridworld-random", vm.StatusMessage);
        Assert.Contains("v9.0", vm.StatusMessage);
    }

    [Fact]
    public void Refresh_log_failure_does_not_commit_new_catalog_or_partially_loaded_metrics()
    {
        var store = CreateStoreWithRun();
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var game = vm.SelectedGame;
        var version = vm.SelectedModelVersion;
        var metrics = vm.SelectedVersionMetrics;
        store.RegisterGame(new GridWorldRandomDescriptor());
        store.AppendMetricPoint("gridworld", "v1.0", new EpisodeMetricPoint(40, 1, 1, 0, DateTimeOffset.UtcNow));
        using var lockedLog = new FileStream(
            store.GetLogPath("gridworld", "v1.0"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        vm.Refresh();

        Assert.Same(game, Assert.Single(vm.Games));
        Assert.Same(version, vm.SelectedModelVersion);
        Assert.Same(metrics, vm.SelectedVersionMetrics);
        Assert.Single(vm.UnregisteredDescriptors);
        Assert.Contains(ErrorCodes.LogReadFailed, vm.StatusMessage);
        Assert.DoesNotContain("Catalog loaded", vm.StatusMessage);
    }

    [Fact]
    public void Registration_followup_refresh_failure_is_not_overwritten_by_success()
    {
        var store = CreateStoreWithRun();
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var game = vm.SelectedGame;
        store.RegisterGame(new GridWorldRandomDescriptor());
        RecordRun(store, "gridworld-random", "v9.0", 9);
        File.WriteAllText(store.GetMetricsPath("gridworld-random", "v9.0"), "{broken");

        Assert.Null(vm.AddSelectedGame());

        Assert.Same(game, vm.SelectedGame);
        Assert.Single(vm.Games);
        Assert.Contains(ErrorCodes.MetricsParseFailed, vm.StatusMessage);
        Assert.DoesNotContain("Registered game", vm.StatusMessage);
        Assert.DoesNotContain("Catalog loaded", vm.StatusMessage);
    }

    [Fact]
    public void Refresh_loads_preserved_version_without_loading_broken_newest_version_first()
    {
        var store = CreateStoreWithRun();
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        RecordRun(store, "gridworld", "v2.0", 2);
        File.WriteAllText(store.GetMetricsPath("gridworld", "v2.0"), "{broken");

        vm.Refresh();

        Assert.Equal("v1.0", vm.SelectedModelVersion!.Version);
        Assert.Single(vm.SelectedVersionMetrics);
        Assert.Equal(2, vm.ModelVersions.Count);
        Assert.Contains("Catalog loaded", vm.StatusMessage);
    }

    [Fact]
    public void Successful_refresh_ignores_null_selection_feedback_from_clearing_bound_collections()
    {
        var store = CreateStoreWithRun();
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        vm.Games.CollectionChanged += (_, _) => vm.SelectedGame = null;
        vm.ModelVersions.CollectionChanged += (_, _) => vm.SelectedModelVersion = null;

        vm.Refresh();

        Assert.Equal("gridworld", vm.SelectedGame!.GameId);
        Assert.Equal("v1.0", vm.SelectedModelVersion!.Version);
        Assert.Single(vm.SelectedVersionMetrics);
        Assert.Contains("Catalog loaded", vm.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Refresh_only_handles_operational_or_already_coded_store_failures(bool coded)
    {
        var failure = new NullReferenceException("Unexpected catalog implementation failure.");
        if (coded)
            ErrorDiagnostic.Annotate(failure, ErrorCodes.CatalogReadFailed);
        var store = new FailingCatalogStore(CreateStoreWithRun());
        var vm = new DashboardViewModel(store, BuiltInGames.All);
        var selected = vm.SelectedGame;
        store.ReadFailure = failure;

        if (coded)
        {
            vm.Refresh();
            Assert.Contains(ErrorCodes.CatalogReadFailed, vm.StatusMessage);
            Assert.Contains("gridworld", vm.StatusMessage);
            Assert.Equal("Catalog refresh", failure.Data["GameTrainer.Context.dashboardOperation"]);
        }
        else
            Assert.Same(failure, Assert.Throws<NullReferenceException>(() => vm.Refresh()));
        Assert.Same(selected, vm.SelectedGame);
    }

    private sealed class FailingCatalogStore(ICatalogStore inner) : ICatalogStore
    {
        public Exception? ReadFailure { get; set; }
        public Exception? RegistrationFailure { get; set; }
        public string RootDirectory => inner.RootDirectory;
        public IReadOnlyList<GameEntry> GetGames() => ReadFailure is { } failure ? throw failure : inner.GetGames();
        public GameEntry? GetGame(string gameId) => inner.GetGame(gameId);
        public GameEntry RegisterGame(GameTrainer.Core.IGameDescriptor descriptor, DateTimeOffset? timestamp = null) =>
            RegistrationFailure is { } failure ? throw failure : inner.RegisterGame(descriptor, timestamp);
        public ModelVersionEntry RecordModelVersion(string gameId, ModelVersionEntry version) =>
            inner.RecordModelVersion(gameId, version);
        public string GetRunDirectory(string gameId, string version) => inner.GetRunDirectory(gameId, version);
        public string GetWeightsPath(string gameId, string version) => inner.GetWeightsPath(gameId, version);
        public void AppendMetricPoint(string gameId, string version, EpisodeMetricPoint point) =>
            inner.AppendMetricPoint(gameId, version, point);
        public IReadOnlyList<EpisodeMetricPoint> ReadMetrics(string gameId, string version) =>
            inner.ReadMetrics(gameId, version);
        public void AppendLogLine(string gameId, string version, string message) =>
            inner.AppendLogLine(gameId, version, message);
        public string ReadTrainingLog(string gameId, string version) => inner.ReadTrainingLog(gameId, version);
    }

    private CatalogStore CreateStoreWithRun()
    {
        var store = new CatalogStore(_tempDir);
        store.RegisterGame(new GridWorldFixedDescriptor());
        RecordRun(store, "gridworld", "v1.0", 1);
        return store;
    }

    private static void RecordRun(CatalogStore store, string gameId, string version, int hour, string? parent = null)
    {
        var time = new DateTimeOffset(2026, 11, 7, hour, 0, 0, TimeSpan.Zero);
        var (weights, metrics, log) = CatalogStore.GetRelativeRunPaths(gameId, version);
        store.AppendMetricPoint(gameId, version, new EpisodeMetricPoint(20, 0.7f, 0.9f, 0, time));
        store.AppendLogLine(gameId, version, $"{version} completed.");
        store.RecordModelVersion(gameId, new ModelVersionEntry(
            version, TrainingModality.Vector,
            parent is null ? GenerationalMode.Scratch : GenerationalMode.CoachAndCopyHead,
            parent, time, 0.7f, 0.9f, 20, weights, metrics, log));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors in temp directory
        }
    }
}
