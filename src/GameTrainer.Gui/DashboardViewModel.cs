using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy.Snake;
using GameTrainer.Games.GridWorld;

namespace GameTrainer.Gui;

public sealed class GameListItemViewModel(GameEntry entry)
{
    public GameEntry Entry => entry;
    public string GameId => entry.GameId;
    public string DisplayName => entry.DisplayName;
    public string Description => entry.Description;

    public string LatestVersionBadge =>
        entry.LatestVersion is { } latest
            ? $"{latest.Version} [{latest.Modality}]"
            : "[Untrained]";

    public string LastUpdatedDisplay =>
        entry.LastUpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public override string ToString() => $"{DisplayName}  ({LatestVersionBadge})";
}

public sealed class ModelVersionRowViewModel(ModelVersionEntry entry)
{
    public ModelVersionEntry Entry => entry;
    public string Version => entry.Version;
    public string StageDisplay => entry.Modality.ToString();
    public string ModeDisplay => entry.Mode.ToString();
    public string TaughtByDisplay =>
        string.IsNullOrWhiteSpace(entry.ParentVersion) ? "(None - Scratch)" : entry.ParentVersion!;
    public string GoalRateDisplay => $"{entry.FinalGoalRate * 100f:0.0}%";
    public string MeanRewardDisplay => $"{entry.FinalMeanReward:+0.00;-0.00}";
    public string EpisodesDisplay => entry.TotalEpisodes.ToString();
    public string UpdatedAtDisplay => entry.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>
/// Observable view-model driving the Windows 2000 Observatory Dashboard.
/// Bound to <see cref="ICatalogStore"/> and discovered <see cref="IGameDescriptor"/> implementations.
/// Operational load failures retain the last successful selection and report through status and local trace.
/// </summary>
public sealed class DashboardViewModel : INotifyPropertyChanged
{
    private readonly ICatalogStore _store;
    private readonly IReadOnlyList<IGameDescriptor> _descriptors;

    private GameListItemViewModel? _selectedGame;
    private ModelVersionRowViewModel? _selectedModelVersion;
    private IGameDescriptor? _selectedDescriptorToAdd;
    private IReadOnlyList<EpisodeMetricPoint> _selectedVersionMetrics = [];
    private IReadOnlyList<EpisodeMetricPoint> _parentVersionMetrics = [];
    private string _selectedVersionTrainingLog = string.Empty;
    private string _statusMessage = "Ready.";
    private bool _isApplyingState;

    /// <summary>Gets all built-in and Game Boy game descriptors discovered by the observatory.</summary>
    public static IReadOnlyList<IGameDescriptor> DefaultDescriptors { get; } =
        [.. BuiltInGames.All, .. GameBoyGames.All];

    /// <summary>
    /// Initializes a new <see cref="DashboardViewModel"/> bound to the given catalog store and game descriptors.
    /// </summary>
    public DashboardViewModel(
        ICatalogStore? store = null,
        IReadOnlyList<IGameDescriptor>? descriptors = null)
    {
        _store = store ?? new CatalogStore();
        _descriptors = descriptors ?? DefaultDescriptors;

        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string CatalogRootPath => _store.RootDirectory;

    public ObservableCollection<GameListItemViewModel> Games { get; } = [];

    public ObservableCollection<IGameDescriptor> UnregisteredDescriptors { get; } = [];

    public ObservableCollection<ModelVersionRowViewModel> ModelVersions { get; } = [];

    public GameListItemViewModel? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (_isApplyingState || ReferenceEquals(_selectedGame, value)) return;
            LoadedSelection selection;
            var version = VersionsFor(value).FirstOrDefault();
            try
            {
                selection = LoadSelection(value, version);
            }
            catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
            {
                ReportFailure(exception, "Game selection", value?.GameId, version?.Version);
                OnPropertyChanged(nameof(SelectedGame));
                return;
            }
            ApplySelection(selection);
            StatusMessage = SelectionStatus(selection);
        }
    }

    public ModelVersionRowViewModel? SelectedModelVersion
    {
        get => _selectedModelVersion;
        set
        {
            if (_isApplyingState || ReferenceEquals(_selectedModelVersion, value)) return;
            LoadedSelection selection;
            try
            {
                selection = LoadSelection(SelectedGame, value);
            }
            catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
            {
                ReportFailure(exception, "Model selection", SelectedGame?.GameId, value?.Version);
                OnPropertyChanged(nameof(SelectedModelVersion));
                return;
            }
            ApplySelection(selection, replaceVersions: false);
            StatusMessage = SelectionStatus(selection);
        }
    }

    public IGameDescriptor? SelectedDescriptorToAdd
    {
        get => _selectedDescriptorToAdd;
        set
        {
            if (ReferenceEquals(_selectedDescriptorToAdd, value)) return;
            _selectedDescriptorToAdd = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanAddGame));
        }
    }

    public bool CanAddGame => SelectedDescriptorToAdd is not null;

    public string SelectedGameTitle =>
        SelectedGame is null
            ? "No Game Selected"
            : $"{SelectedGame.DisplayName} ({SelectedGame.GameId})";

    public string SelectedGameMetaSummary =>
        SelectedGame is null
            ? "Select or add a game from the left panel."
            : $"Latest Model: {SelectedGame.LatestVersionBadge}   |   " +
              $"Last Updated: {SelectedGame.LastUpdatedDisplay}   |   " +
              $"Total Versions: {SelectedGame.Entry.Versions.Count}";

    public IReadOnlyList<EpisodeMetricPoint> SelectedVersionMetrics
    {
        get => _selectedVersionMetrics;
        private set
        {
            _selectedVersionMetrics = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<EpisodeMetricPoint> ParentVersionMetrics
    {
        get => _parentVersionMetrics;
        private set
        {
            _parentVersionMetrics = value;
            OnPropertyChanged();
        }
    }

    public string SelectedVersionTrainingLog
    {
        get => _selectedVersionTrainingLog;
        private set
        {
            _selectedVersionTrainingLog = value;
            OnPropertyChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            _statusMessage = value;
            OnPropertyChanged();
        }
    }

    public GameEntry? AddSelectedGame()
    {
        if (SelectedDescriptorToAdd is null)
        {
            return null;
        }

        var descriptor = SelectedDescriptorToAdd;
        GameEntry entry;
        try
        {
            entry = _store.RegisterGame(descriptor);
        }
        catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
        {
            ReportFailure(exception, "Game registration", descriptor.Id, null);
            return null;
        }
        if (!TryRefresh(entry.GameId))
            return null;
        StatusMessage = $"Registered game '{descriptor.DisplayName}' ({descriptor.Id}) in catalog.";
        return entry;
    }

    public void Refresh(string? selectGameId = null) => TryRefresh(selectGameId);

    private bool TryRefresh(string? selectGameId)
    {
        var previousGameId = selectGameId ?? SelectedGame?.GameId;
        var previousVersion = string.Equals(previousGameId, SelectedGame?.GameId, StringComparison.OrdinalIgnoreCase)
            ? SelectedModelVersion?.Version
            : null;
        GameListItemViewModel[] games;
        IGameDescriptor[] unregistered;
        LoadedSelection selection;
        var gameId = previousGameId;
        var version = previousVersion;
        try
        {
            var catalogGames = _store.GetGames();
            games = catalogGames.Select(g => new GameListItemViewModel(g)).ToArray();
            var registeredIds = catalogGames.Select(g => g.GameId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            unregistered = _descriptors.Where(d => !registeredIds.Contains(d.Id)).ToArray();
            var game = games.FirstOrDefault(g =>
                           string.Equals(g.GameId, previousGameId, StringComparison.OrdinalIgnoreCase))
                       ?? games.FirstOrDefault();
            var versions = VersionsFor(game);
            var selectedVersion = versions.FirstOrDefault(v =>
                                      string.Equals(v.Version, previousVersion, StringComparison.OrdinalIgnoreCase))
                                  ?? versions.FirstOrDefault();
            gameId = game?.GameId;
            version = selectedVersion?.Version;
            selection = LoadSelection(game, selectedVersion, versions);
        }
        catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
        {
            ReportFailure(exception, "Catalog refresh", gameId, version);
            return false;
        }

        ApplySelection(selection, games, unregistered);
        StatusMessage = $"Catalog loaded ({Games.Count} game(s), {UnregisteredDescriptors.Count} available to add).";
        return true;
    }

    private static ModelVersionRowViewModel[] VersionsFor(GameListItemViewModel? game) =>
        game?.Entry.Versions.OrderByDescending(v => v.UpdatedAt)
            .Select(v => new ModelVersionRowViewModel(v)).ToArray() ?? [];

    private LoadedSelection LoadSelection(
        GameListItemViewModel? game,
        ModelVersionRowViewModel? version,
        IReadOnlyList<ModelVersionRowViewModel>? versions = null)
    {
        versions ??= VersionsFor(game);
        if (game is null || version is null)
        {
            return new LoadedSelection(game, versions, null, [], [], "No model version selected.");
        }

        var metrics = _store.ReadMetrics(game.GameId, version.Version);
        var parentVer = version.Entry.ParentVersion;
        var parentMetrics = !string.IsNullOrWhiteSpace(parentVer)
            ? _store.ReadMetrics(game.GameId, parentVer!)
            : [];
        var log = _store.ReadTrainingLog(game.GameId, version.Version);
        return new LoadedSelection(game, versions, version, metrics, parentMetrics,
            string.IsNullOrWhiteSpace(log) ? $"(No log entries found for {game.GameId} {version.Version})" : log);
    }

    private void ApplySelection(
        LoadedSelection selection,
        IReadOnlyList<GameListItemViewModel>? games = null,
        IReadOnlyList<IGameDescriptor>? unregistered = null,
        bool replaceVersions = true)
    {
        // Clearing bound collections can synchronously push null selections back through the setters.
        _isApplyingState = true;
        try
        {
            _selectedGame = selection.Game;
            _selectedModelVersion = selection.Version;
            _selectedVersionMetrics = selection.Metrics;
            _parentVersionMetrics = selection.ParentMetrics;
            _selectedVersionTrainingLog = selection.Log;
            if (games is not null)
            {
                Games.Clear();
                foreach (var game in games)
                    Games.Add(game);
            }
            if (unregistered is not null)
            {
                UnregisteredDescriptors.Clear();
                foreach (var descriptor in unregistered)
                    UnregisteredDescriptors.Add(descriptor);
                SelectedDescriptorToAdd = UnregisteredDescriptors.FirstOrDefault();
            }
            if (replaceVersions)
            {
                ModelVersions.Clear();
                foreach (var version in selection.Versions)
                    ModelVersions.Add(version);
            }
            OnPropertyChanged(nameof(SelectedGame));
            OnPropertyChanged(nameof(SelectedGameTitle));
            OnPropertyChanged(nameof(SelectedGameMetaSummary));
            OnPropertyChanged(nameof(SelectedModelVersion));
            OnPropertyChanged(nameof(SelectedVersionMetrics));
            OnPropertyChanged(nameof(ParentVersionMetrics));
            OnPropertyChanged(nameof(SelectedVersionTrainingLog));
        }
        finally
        {
            _isApplyingState = false;
        }
    }

    private void ReportFailure(Exception exception, string operation, string? gameId, string? version)
    {
        ErrorDiagnostic.Annotate(exception, null,
            ("dashboardOperation", operation), ("dashboardGameId", gameId), ("dashboardVersion", version));
        StatusMessage = $"{operation} failed: {ErrorDiagnostic.Format(exception, includeDetails: false)}";
        Trace.TraceError($"{operation} failed: {ErrorDiagnostic.Format(exception)}");
    }

    private static string SelectionStatus(LoadedSelection selection) =>
        selection.Game is null ? "No game selected."
        : selection.Version is null ? $"Selected game '{selection.Game.GameId}' (no model version)."
        : $"Loaded artifacts for {selection.Game.GameId} {selection.Version.Version}.";

    private sealed record LoadedSelection(
        GameListItemViewModel? Game,
        IReadOnlyList<ModelVersionRowViewModel> Versions,
        ModelVersionRowViewModel? Version,
        IReadOnlyList<EpisodeMetricPoint> Metrics,
        IReadOnlyList<EpisodeMetricPoint> ParentMetrics,
        string Log);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
