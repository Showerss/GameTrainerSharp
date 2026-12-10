using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.GameBoy.Snake;

/// <summary>
/// <see cref="IGameDescriptor"/> for Game Boy Snake (<c>gb-snake</c>), resolving the vendored MIT ROM
/// and SameBoy libretro core (or a supplied test <see cref="IGameBoyCore"/> factory) to create a
/// <see cref="GameBoyEnvironment"/>.
/// </summary>
public sealed class GbSnakeDescriptor : IGameDescriptor
{
    private const int MinimumGameBoyRomLength = 0x150;
    private const int HeaderChecksumStart = 0x134;
    private const int HeaderChecksumEnd = 0x14D;

    private readonly string? _romPath;
    private readonly string? _corePath;
    private readonly Func<IGameBoyCore>? _coreFactory;
    private readonly GameBoyGameProfile _profile;

    /// <summary>
    /// Initializes a new <see cref="GbSnakeDescriptor"/> with optional ROM path, native core path,
    /// or core factory overrides.
    /// </summary>
    /// <param name="romPath">Optional explicit path to a Game Boy Snake <c>.gb</c> ROM file.</param>
    /// <param name="corePath">Optional explicit path to the native <c>sameboy_libretro</c> shared library.</param>
    /// <param name="coreFactory">
    /// Optional factory for constructing an <see cref="IGameBoyCore"/> (useful for unit testing).
    /// </param>
    public GbSnakeDescriptor(
        string? romPath = null,
        string? corePath = null,
        Func<IGameBoyCore>? coreFactory = null)
    {
        _romPath = romPath;
        _corePath = corePath;
        _coreFactory = coreFactory;
        _profile = GbSnakeProfile.Create();
        Spec = _profile.BuildSpec();
    }

    /// <summary>Gets the stable game identifier (<c>gb-snake</c>).</summary>
    public string Id => _profile.Id;

    /// <summary>Gets the human-readable display name.</summary>
    public string DisplayName => _profile.DisplayName;

    /// <summary>Gets the short description of the Game Boy Snake task.</summary>
    public string Description => _profile.Description;

    /// <summary>Gets the static observation and action specification.</summary>
    public EnvironmentSpec Spec { get; }

    /// <summary>
    /// Creates a new <see cref="GameBoyEnvironment"/> configured for Game Boy Snake that draws each episode from
    /// <see cref="GbSnakeProfile.TrainingLayouts"/>. Validates the ROM image before initializing the emulator core.
    /// </summary>
    /// <param name="rng">Optional random number generator for start-layout selection and episode-start jitter.</param>
    /// <returns>A ready-to-reset <see cref="GameBoyEnvironment"/> instance.</returns>
    public IGameEnvironment CreateEnvironment(Random? rng = null) =>
        CreateEnvironment(rng, GbSnakeProfile.TrainingLayouts);

    /// <summary>
    /// Creates a new <see cref="GameBoyEnvironment"/> configured for Game Boy Snake that draws each episode from
    /// <paramref name="layouts"/> (for example, <see cref="GbSnakeProfile.EvaluationLayouts"/>
    /// for held-out evaluation).
    /// Validates the ROM image before initializing the emulator core.
    /// </summary>
    /// <param name="rng">Optional random number generator for start-layout selection and episode-start jitter.</param>
    /// <param name="layouts">Start layouts the environment draws from on each reset.</param>
    /// <returns>A ready-to-reset <see cref="GameBoyEnvironment"/> instance.</returns>
    public IGameEnvironment CreateEnvironment(Random? rng, StartLayoutRange layouts)
    {
        var resolvedRomPath = ResolveDefaultRomPath(_romPath);
        var romBytes = LoadAndValidateRom(resolvedRomPath);

        var core = _coreFactory is not null
            ? _coreFactory()
            : new LibretroGameBoyCore(ResolveDefaultCorePath(_corePath));

        try
        {
            return new GameBoyEnvironment(core, _profile, romBytes, rng, layouts: layouts);
        }
        catch
        {
            core.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Resolves the Game Boy Snake ROM path by honoring <paramref name="overridePath"/> if provided,
    /// otherwise searching <c>roms/gb-snake/snake.gb</c> from <paramref name="rootDirectory"/>,
    /// <see cref="Directory.GetCurrentDirectory"/>, and <see cref="AppContext.BaseDirectory"/> upwards.
    /// </summary>
    /// <param name="overridePath">Optional explicit ROM path override.</param>
    /// <param name="rootDirectory">Optional root directory to probe first.</param>
    /// <returns>The resolved absolute path to the ROM file.</returns>
    public static string ResolveDefaultRomPath(string? overridePath = null, string? rootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath);
        }

        var relativePath = Path.Combine("roms", "gb-snake", "snake.gb");
        if (TryFindUpwards(relativePath, rootDirectory, out var found))
        {
            return found;
        }

        var baseDir = !string.IsNullOrWhiteSpace(rootDirectory)
            ? rootDirectory
            : Directory.GetCurrentDirectory();
        return Path.GetFullPath(Path.Combine(baseDir, relativePath));
    }

    /// <summary>
    /// Resolves the default native SameBoy libretro core path, searching upwards from the current
    /// working directory and <see cref="AppContext.BaseDirectory"/> to locate the repository root
    /// when running from nested build or test output folders.
    /// </summary>
    /// <param name="overridePath">Optional explicit native core library path override.</param>
    /// <param name="rootDirectory">Optional root directory to probe first.</param>
    /// <returns>The resolved absolute path to the native core library.</returns>
    public static string ResolveDefaultCorePath(string? overridePath = null, string? rootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath);
        }

        var fileName = OperatingSystem.IsWindows()
            ? "sameboy_libretro.dll"
            : OperatingSystem.IsMacOS()
                ? "sameboy_libretro.dylib"
                : "sameboy_libretro.so";

        var relativePath = Path.Combine("artifacts", "emulators", "sameboy", fileName);
        if (TryFindUpwards(relativePath, rootDirectory, out var found))
        {
            return found;
        }

        return LibretroGameBoyCore.ResolveDefaultCorePath(overridePath: null, rootDirectory: rootDirectory);
    }

    /// <summary>
    /// Reads and validates a Game Boy ROM file's minimum size and cartridge header checksum (<c>0x014D</c>),
    /// throwing an <see cref="ErrorCodes.GbRomInvalid"/> diagnostic on missing or corrupt files.
    /// </summary>
    /// <param name="romPath">Filesystem path to the Game Boy ROM file.</param>
    /// <returns>The validated raw ROM bytes.</returns>
    public static byte[] LoadAndValidateRom(string romPath)
    {
        if (string.IsNullOrWhiteSpace(romPath) || !File.Exists(romPath))
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Game Boy ROM file was not found at '{romPath}'."),
                ErrorCodes.GbRomInvalid,
                ("romPath", romPath ?? string.Empty));
        }

        byte[] romBytes;
        try
        {
            romBytes = File.ReadAllBytes(romPath);
        }
        catch (Exception ex) when (ErrorDiagnostic.IsOperational(ex))
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Failed to read Game Boy ROM file at '{romPath}'.", ex),
                ErrorCodes.GbRomInvalid,
                ("romPath", romPath));
        }

        if (romBytes.Length < MinimumGameBoyRomLength)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Game Boy ROM at '{romPath}' is too small ({romBytes.Length} bytes; " +
                    $"expected at least {MinimumGameBoyRomLength} bytes)."),
                ErrorCodes.GbRomInvalid,
                ("romPath", romPath),
                ("romLength", romBytes.Length));
        }

        byte computedChecksum = 0;
        for (var i = HeaderChecksumStart; i < HeaderChecksumEnd; i++)
        {
            computedChecksum = (byte)(computedChecksum - romBytes[i] - 1);
        }

        var headerChecksum = romBytes[HeaderChecksumEnd];
        if (computedChecksum != headerChecksum)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Game Boy ROM at '{romPath}' failed header checksum validation " +
                    $"(expected 0x{computedChecksum:X2}, found 0x{headerChecksum:X2})."),
                ErrorCodes.GbRomInvalid,
                ("romPath", romPath),
                ("romLength", romBytes.Length));
        }

        return romBytes;
    }

    private static bool TryFindUpwards(string relativePath, string? rootDirectory, out string resolvedPath)
    {
        var startDirectories = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            startDirectories.Add(rootDirectory);
        }

        startDirectories.Add(Directory.GetCurrentDirectory());
        startDirectories.Add(AppContext.BaseDirectory);

        foreach (var start in startDirectories)
        {
            var dir = new DirectoryInfo(Path.GetFullPath(start));
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, relativePath);
                if (File.Exists(candidate))
                {
                    resolvedPath = Path.GetFullPath(candidate);
                    return true;
                }

                dir = dir.Parent;
            }
        }

        resolvedPath = string.Empty;
        return false;
    }
}

/// <summary>
/// Discovery registry for all emulated Game Boy games in <c>GameTrainer.GameBoy</c>.
/// </summary>
public static class GameBoyGames
{
    /// <summary>Gets all registered Game Boy game descriptors.</summary>
    public static IReadOnlyList<IGameDescriptor> All { get; } =
    [
        new GbSnakeDescriptor()
    ];

    /// <summary>
    /// Looks up a registered Game Boy game descriptor by case-insensitive game ID.
    /// </summary>
    /// <param name="id">Game identifier (for example, <c>gb-snake</c>).</param>
    /// <returns>The matching <see cref="IGameDescriptor"/>, or <see langword="null"/> if not found.</returns>
    public static IGameDescriptor? FindById(string id) =>
        All.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));
}
