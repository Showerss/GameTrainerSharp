using System.Text;
using System.Text.Json;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Core.Catalog;

/// <summary>
/// Local file-based implementation of <see cref="ICatalogStore"/>.
/// Uses atomic temporary-file replacement for <c>catalog.json</c> and <see cref="FileShare.ReadWrite"/>
/// for <c>metrics.jsonl</c> and <c>training.log</c> so the CLI runner and Avalonia GUI can run concurrently.
/// </summary>
public sealed class CatalogStore : ICatalogStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions JsonLineOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _sync = new();

    public CatalogStore(string? rootDirectory = null)
    {
        RootDirectory = ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => string.IsNullOrWhiteSpace(rootDirectory)
                ? ResolveDefaultRootDirectory()
                : Path.GetFullPath(rootDirectory), ("path", rootDirectory));
        ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed,
            () => Directory.CreateDirectory(RootDirectory), ("path", RootDirectory));
    }

    public string RootDirectory { get; }

    public string CatalogFilePath => Path.Combine(RootDirectory, "catalog.json");

    public static string ResolveDefaultRootDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GameTrainerSharp.slnx")))
            {
                return Path.Combine(dir.FullName, "artifacts");
            }
            dir = dir.Parent;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "artifacts");
    }

    public IReadOnlyList<GameEntry> GetGames()
    {
        lock (_sync)
        {
            return LoadDocumentUnsafe().Games;
        }
    }

    public GameEntry? GetGame(string gameId)
    {
        return GetGames().FirstOrDefault(g =>
            string.Equals(g.GameId, gameId, StringComparison.OrdinalIgnoreCase));
    }

    public GameEntry RegisterGame(IGameDescriptor descriptor, DateTimeOffset? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var now = timestamp ?? DateTimeOffset.UtcNow;

        lock (_sync)
        {
            var doc = LoadDocumentUnsafe(descriptor.Id);
            var existing = doc.Games.FirstOrDefault(g =>
                string.Equals(g.GameId, descriptor.Id, StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                return existing;
            }

            var added = new GameEntry(
                GameId: descriptor.Id,
                DisplayName: descriptor.DisplayName,
                Description: descriptor.Description,
                AddedAt: now,
                LastUpdatedAt: now,
                Versions: []);

            var updatedGames = doc.Games.Append(added).ToList();
            SaveDocumentUnsafe(new CatalogDocument(updatedGames), descriptor.Id);
            return added;
        }
    }

    public ModelVersionEntry RecordModelVersion(string gameId, ModelVersionEntry version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentNullException.ThrowIfNull(version);

        lock (_sync)
        {
            var doc = LoadDocumentUnsafe(gameId, version.Version);
            var index = doc.Games.ToList().FindIndex(g =>
                string.Equals(g.GameId, gameId, StringComparison.OrdinalIgnoreCase));

            if (index < 0)
            {
                throw ErrorDiagnostic.Annotate(
                    new InvalidOperationException($"Game '{gameId}' is not registered in the catalog."),
                    ErrorCodes.CatalogGameNotRegistered, ("gameId", gameId), ("version", version.Version));
            }

            var game = doc.Games[index];
            var versions = game.Versions
                .Where(v => !string.Equals(v.Version, version.Version, StringComparison.OrdinalIgnoreCase))
                .Append(version)
                .OrderByDescending(v => v.UpdatedAt)
                .ToList();

            var updatedGame = game with
            {
                LastUpdatedAt = versions[0].UpdatedAt,
                Versions = versions
            };

            var gamesList = doc.Games.ToList();
            gamesList[index] = updatedGame;
            SaveDocumentUnsafe(new CatalogDocument(gamesList), gameId, version.Version);
            return version;
        }
    }

    public string GetRunDirectory(string gameId, string version)
    {
        var dir = Path.Combine(RootDirectory, "runs", SanitizeSegment(gameId), SanitizeSegment(version));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetWeightsPath(string gameId, string version) =>
        Path.Combine(GetRunDirectory(gameId, version), "model.pt");

    public string GetMetricsPath(string gameId, string version) =>
        Path.Combine(GetRunDirectory(gameId, version), "metrics.jsonl");

    public string GetLogPath(string gameId, string version) =>
        Path.Combine(GetRunDirectory(gameId, version), "training.log");

    public static (string WeightsRel, string MetricsRel, string LogRel) GetRelativeRunPaths(
        string gameId, string version)
    {
        var prefix = $"runs/{SanitizeSegment(gameId)}/{SanitizeSegment(version)}";
        return ($"{prefix}/model.pt", $"{prefix}/metrics.jsonl", $"{prefix}/training.log");
    }

    public void AppendMetricPoint(string gameId, string version, EpisodeMetricPoint point) =>
        WithArtifact(ErrorCodes.MetricsWriteFailed, gameId, version, "metrics.jsonl", path =>
    {
        var line = JsonSerializer.Serialize(point, JsonLineOptions) + Environment.NewLine;

        lock (_sync)
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(line);
        }
    });

    public IReadOnlyList<EpisodeMetricPoint> ReadMetrics(string gameId, string version) =>
        WithArtifact<IReadOnlyList<EpisodeMetricPoint>>(
            ErrorCodes.MetricsReadFailed, gameId, version, "metrics.jsonl", path =>
    {
        var points = new List<EpisodeMetricPoint>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lineNumber = 0;
            while (reader.ReadLine() is { } line)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line)) continue;
                var point = ErrorDiagnostic.Run(ErrorCodes.MetricsParseFailed,
                    () => JsonSerializer.Deserialize<EpisodeMetricPoint>(line, JsonLineOptions)
                        ?? throw new JsonException("A metric record must not be null."),
                    ("line", lineNumber));
                points.Add(point);
            }
        }
        catch (FileNotFoundException)
        {
            return [];
        }

        return points.OrderBy(p => p.Episode).ToList();
    });

    public void AppendLogLine(string gameId, string version, string message) =>
        WithArtifact(ErrorCodes.LogWriteFailed, gameId, version, "training.log", path =>
    {
        var line = $"[{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";

        lock (_sync)
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(line);
        }
    });

    public string ReadTrainingLog(string gameId, string version) =>
        WithArtifact(ErrorCodes.LogReadFailed, gameId, version, "training.log", path =>
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return string.Empty;
        }
    });

    private CatalogDocument LoadDocumentUnsafe(string? gameId = null, string? version = null) =>
        ErrorDiagnostic.Run(ErrorCodes.CatalogReadFailed, () =>
    {
        try
        {
            using var stream = new FileStream(CatalogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var document = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions);
            if (document?.Games is null)
                throw new JsonException("The catalog must contain a non-null games collection.");
            return document;
        }
        catch (FileNotFoundException)
        {
            return new CatalogDocument([]);
        }
    }, ("path", CatalogFilePath), ("gameId", gameId), ("version", version));

    private void SaveDocumentUnsafe(CatalogDocument document, string gameId, string? version = null) =>
        ErrorDiagnostic.Run(ErrorCodes.CatalogWriteFailed, () =>
    {
        Directory.CreateDirectory(RootDirectory);
        var tempPath = $"{CatalogFilePath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(document, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, CatalogFilePath, overwrite: true);
    }, ("path", CatalogFilePath), ("gameId", gameId), ("version", version));

    private T WithArtifact<T>(string code, string gameId, string version, string fileName, Func<string, T> operation)
    {
        var path = RootDirectory;
        try
        {
            var directory = Path.Combine(RootDirectory, "runs", SanitizeSegment(gameId), SanitizeSegment(version));
            path = Path.Combine(directory, fileName);
            Directory.CreateDirectory(directory);
            return operation(path);
        }
        catch (Exception error) when (ErrorDiagnostic.IsOperational(error))
        {
            ErrorDiagnostic.Annotate(error, code, ("path", path), ("gameId", gameId), ("version", version));
            throw;
        }
    }

    private void WithArtifact(string code, string gameId, string version, string fileName, Action<string> operation) =>
        WithArtifact<object?>(code, gameId, version, fileName, path =>
        {
            operation(path);
            return null;
        });

    private static string SanitizeSegment(string segment)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(segment.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
    }
}
