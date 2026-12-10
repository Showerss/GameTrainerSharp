using GameTrainer.Brain;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy.Snake;
using GameTrainer.Games.GridWorld;

namespace GameTrainer.Runner;

/// <summary>Validated training options; parsing does not create a catalog or policy.</summary>
public sealed record RunnerOptions(
    string GameId,
    string Version,
    TrainingModality Modality,
    GenerationalMode Mode,
    string? ParentVersion,
    int Episodes,
    string? CatalogDirectory,
    string? RomPath = null,
    string? CorePath = null);

/// <summary>Command entry point with the same console output as the executable.</summary>
public static class RunnerCommand
{
    /// <summary>Gets all built-in and Game Boy game descriptors recognized by the CLI runner.</summary>
    public static IReadOnlyList<IGameDescriptor> AllDescriptors { get; } =
        [.. BuiltInGames.All, .. GameBoyGames.All];

    /// <summary>
    /// Runs the CLI command, returning 0 on success, 2 on unqualified benchmark, or 1 on operational failure.
    /// </summary>
    public static int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        output ??= Console.Out;
        error ??= Console.Error;
        RunnerOptions? options = null;
        CatalogStore? store = null;
        var logInitialized = false;
        try
        {
            if (args.Length > 0 && args[0] == "v1")
                return V1Command.Run(args[1..], output, error);
            if (args.Length > 0 && args[0] == "v1.1")
                return V11SnakeCommand.Run(args[1..], output, error);
            if (args is ["baseline"] or ["gridworld-vision"])
                RunRandomBaseline(args[0], output);
            else
            {
                options = ParseOptions(args);
                store = new CatalogStore(options.CatalogDirectory);
                RunTraining(options, store, output, () => logInitialized = true);
            }
            return 0;
        }
        catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
        {
            ErrorDiagnostic.Annotate(exception, null,
                ("gameId", options?.GameId), ("runVersion", options?.Version));
            var diagnostic = ErrorDiagnostic.Format(exception);
            error.WriteLine(diagnostic);
            if (logInitialized && store is not null && options is not null)
            {
                try
                {
                    store.AppendLogLine(options.GameId, options.Version, diagnostic);
                }
                catch (Exception logException) when (ErrorDiagnostic.IsOperational(logException))
                {
                    ErrorDiagnostic.Annotate(logException, ErrorCodes.LogWriteFailed,
                        ("gameId", options.GameId), ("runVersion", options.Version));
                    error.WriteLine(ErrorDiagnostic.Format(logException));
                }
            }
            return 1;
        }
    }

    /// <summary>Parses and validates training CLI arguments without creating files or policies.</summary>
    public static RunnerOptions ParseOptions(string[] args)
    {
        var gameId = GetOption(args, "--game") ?? "gridworld";
        var version = GetOption(args, "--version") ?? "v1.0";
        var modalityValue = GetOption(args, "--modality") ?? "Vector";
        var modeValue = GetOption(args, "--mode") ?? "Scratch";
        var parentVersion = GetOption(args, "--parent");
        var episodesValue = GetOption(args, "--episodes");
        var catalogDirectory = GetOption(args, "--catalog");
        var romPath = GetOption(args, "--rom");
        var corePath = GetOption(args, "--core");

        if (!Enum.TryParse<TrainingModality>(modalityValue, true, out var modality) || !Enum.IsDefined(modality))
            throw InvalidOption("--modality", modalityValue);
        if (!Enum.TryParse<GenerationalMode>(modeValue, true, out var mode) || !Enum.IsDefined(mode))
            throw InvalidOption("--mode", modeValue);

        var episodes = 120;
        if (episodesValue is not null &&
            (!int.TryParse(episodesValue, out episodes) || episodes <= 0))
            throw InvalidOption("--episodes", episodesValue);

        if (FindDescriptor(gameId) is null)
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Unknown game '{gameId}'. Available games: {string.Join(", ", AllDescriptors.Select(g => g.Id))}"),
                ErrorCodes.CliUnknownGame, ("gameId", gameId));
        if (parentVersion is not null && string.IsNullOrWhiteSpace(parentVersion))
            throw InvalidOption("--parent", parentVersion);
        if (romPath is not null && string.IsNullOrWhiteSpace(romPath))
            throw InvalidOption("--rom", romPath);
        if (corePath is not null && string.IsNullOrWhiteSpace(corePath))
            throw InvalidOption("--core", corePath);
        if (mode is GenerationalMode.Coach or GenerationalMode.CoachAndCopyHead && parentVersion is null)
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"A parent model version is required for {mode} mode."),
                ErrorCodes.ModelParentNotFound, ("gameId", gameId), ("mode", mode));

        return new RunnerOptions(
            gameId, version, modality, mode, parentVersion, episodes, catalogDirectory, romPath, corePath);
    }

    private static IGameDescriptor? FindDescriptor(string gameId, string? romPath = null, string? corePath = null)
    {
        if (string.Equals(gameId, GbSnakeProfile.GameId, StringComparison.OrdinalIgnoreCase))
            return new GbSnakeDescriptor(romPath: romPath, corePath: corePath);
        return AllDescriptors.FirstOrDefault(g => string.Equals(g.Id, gameId, StringComparison.OrdinalIgnoreCase));
    }

    private static void RunTraining(
        RunnerOptions options, CatalogStore store, TextWriter output, Action markLogInitialized)
    {
        var (gameId, version, modality, mode, parentVersion, episodes, _, romPath, corePath) = options;
        var descriptor = FindDescriptor(gameId, romPath, corePath)!;
        using var parentPolicy = LoadParentPolicy(store, descriptor, parentVersion);
        store.RegisterGame(descriptor);

        using (var studentPolicy = new ModularPolicy(descriptor.Spec, modality))
        {
            var env = descriptor.CreateEnvironment();
            using var disposableEnv = env as IDisposable;
            var trainer = new GenerationalPpoTrainer();
            var config = new TrainingConfig(
                TotalEpisodes: episodes,
                BatchEpisodes: Math.Min(10, Math.Max(1, episodes / 6)),
                UpdateEpochs: 4,
                LearningRate: 3e-3f,
                InitialDistillationWeight: 1.0f,
                DistillationWarmupEpisodes: Math.Max(10, (int)(episodes * 0.7)));

            output.WriteLine($"=== GameTrainer.Runner: {descriptor.DisplayName} ({descriptor.Id}) ===");
            output.WriteLine($"  Version  : {version}");
            output.WriteLine($"  Modality : {modality}");
            output.WriteLine(
                $"  Mode     : {mode}" + (parentVersion is not null ? $" (Taught by {parentVersion})" : ""));
            output.WriteLine($"  Episodes : {episodes}");
            output.WriteLine($"  Catalog  : {store.RootDirectory}");

            var summary = trainer.Train(
                env,
                studentPolicy,
                parent: parentPolicy,
                mode: mode,
                config: config,
                onMetric: point => store.AppendMetricPoint(descriptor.Id, version, point),
                onLog: line =>
                {
                    store.AppendLogLine(descriptor.Id, version, line);
                    markLogInitialized();
                    output.WriteLine($"  {line}");
                });

            var weightsPath = ErrorDiagnostic.Run(ErrorCodes.ModelSaveFailed,
                () => store.GetWeightsPath(descriptor.Id, version),
                ("gameId", descriptor.Id), ("runVersion", version), ("policyRole", "student"));
            ErrorDiagnostic.Run(ErrorCodes.ModelSaveFailed, () => studentPolicy.SaveWeights(weightsPath),
                ("gameId", descriptor.Id), ("runVersion", version), ("policyRole", "student"));

            var (weightsRel, metricsRel, logRel) = CatalogStore.GetRelativeRunPaths(descriptor.Id, version);
            var versionEntry = new ModelVersionEntry(
                Version: version,
                Modality: modality,
                Mode: mode,
                ParentVersion: parentVersion,
                UpdatedAt: DateTimeOffset.UtcNow,
                FinalMeanReward: summary.FinalMeanReward,
                FinalGoalRate: summary.FinalGoalRate,
                TotalEpisodes: summary.TotalEpisodes,
                WeightsRelativePath: weightsRel,
                MetricsRelativePath: metricsRel,
                LogRelativePath: logRel);

            store.RecordModelVersion(descriptor.Id, versionEntry);
            output.WriteLine($"Saved model '{version}' -> {weightsPath}");
        }
    }

    private static ModularPolicy? LoadParentPolicy(
        CatalogStore store, IGameDescriptor descriptor, string? parentVersion)
    {
        if (parentVersion is null) return null;
        var parentMeta = store.GetGame(descriptor.Id)?.Versions.FirstOrDefault(version =>
            string.Equals(version.Version, parentVersion, StringComparison.OrdinalIgnoreCase))
            ?? throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Parent model version '{parentVersion}' was not found for game '{descriptor.Id}'."),
                ErrorCodes.ModelParentNotFound,
                ("gameId", descriptor.Id), ("parentVersion", parentVersion));

        // Check the artifact without File.Exists, which also returns false for access and path errors.
        var parentPath = ErrorDiagnostic.Run(ErrorCodes.ModelLoadFailed, () =>
            Path.Combine(store.RootDirectory, CatalogStore.GetRelativeRunPaths(descriptor.Id, parentMeta.Version)
                .WeightsRel.Replace('/', Path.DirectorySeparatorChar)),
            ("gameId", descriptor.Id), ("parentVersion", parentVersion), ("policyRole", "parent"));
        ErrorDiagnostic.Run(ErrorCodes.ModelLoadFailed, () =>
        {
            try
            {
                if ((File.GetAttributes(parentPath) & FileAttributes.Directory) != 0)
                    throw new IOException("The parent weights path is a directory, not a checkpoint file.");
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                ErrorDiagnostic.Annotate(exception, ErrorCodes.ModelParentWeightsNotFound);
                throw;
            }
        }, ("gameId", descriptor.Id), ("parentVersion", parentVersion), ("path", parentPath));

        parentPath = ErrorDiagnostic.Run(ErrorCodes.ModelLoadFailed,
            () => store.GetWeightsPath(descriptor.Id, parentMeta.Version),
            ("gameId", descriptor.Id), ("parentVersion", parentVersion), ("policyRole", "parent"));
        var policy = new ModularPolicy(descriptor.Spec, parentMeta.Modality);
        var loaded = false;
        try
        {
            ErrorDiagnostic.Run(ErrorCodes.ModelLoadFailed, () => policy.LoadWeights(parentPath),
                ("gameId", descriptor.Id), ("parentVersion", parentVersion), ("policyRole", "parent"));
            loaded = true;
            return policy;
        }
        finally
        {
            if (!loaded) policy.Dispose();
        }
    }

    private static string? GetOption(string[] args, string flag)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (!string.Equals(args[index], flag, StringComparison.OrdinalIgnoreCase)) continue;
            if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw InvalidOption(flag, "<missing>");
            return args[index + 1];
        }
        return null;
    }

    private static ArgumentException InvalidOption(string option, string value) =>
        ErrorDiagnostic.Annotate(
            new ArgumentException($"Invalid value '{value}' for option '{option}'."),
            ErrorCodes.CliInvalidOption, ("option", option), ("value", value));

    private static void RunRandomBaseline(string modeArg, TextWriter output)
    {
        var (env, label, episodes) = modeArg switch
        {
            "gridworld-vision" => (
                (IEnvironment<float[], Move>)new RandomStartEnvironment(
                    maxSteps: RandomStartEnvironment.VisionTaskStepCap),
                "GridWorld (random start, 25-step cap)",
                1000),
            _ => (
                (IEnvironment<float[], Move>)new GridWorldEnvironment(),
                "GridWorld (fixed start)",
                1000),
        };

        var policy = new RandomPolicy();
        float totalReward = 0f;
        var goals = 0;
        for (var ep = 0; ep < episodes; ep++)
        {
            var obs = env.Reset();
            while (true)
            {
                var result = env.Step(policy.Act(obs));
                totalReward += result.Reward;
                obs = result.Observation;
                if (result.Terminated) goals++;
                if (result.Done) break;
            }
        }

        output.WriteLine($"{label}: {episodes} episodes, random policy");
        output.WriteLine($"  mean reward : {totalReward / episodes:+0.00;-0.00}");
        output.WriteLine($"  goal rate   : {100.0 * goals / episodes:0.#}%");
    }
}
