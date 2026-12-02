namespace GameTrainer.Core.Diagnostics;

/// <summary>Stable diagnostic identifiers. Values are shared by libraries, CLI reports, and dashboard status.</summary>
public static class ErrorCodes
{
    public const string LiveWindowNotFound = "LIVE_WINDOW_NOT_FOUND";
    public const string LiveFocusFailed = "LIVE_FOCUS_FAILED";
    public const string LiveInputFailed = "LIVE_INPUT_FAILED";
    public const string LiveCaptureFailed = "LIVE_CAPTURE_FAILED";
    public const string LiveBoardNotFound = "LIVE_BOARD_NOT_FOUND";
    public const string LiveReadFailed = "LIVE_READ_FAILED";
    public const string LiveReadTimeout = "LIVE_READ_TIMEOUT";
    public const string ObsVectorSizeMismatch = "OBS_VECTOR_SIZE_MISMATCH";
    public const string ObsRegionInvalid = "OBS_REGION_INVALID";
    public const string ObsShapeInvalid = "OBS_SHAPE_INVALID";
    public const string ObsModalityUnsupported = "OBS_MODALITY_UNSUPPORTED";
    public const string CliInvalidOption = "CLI_INVALID_OPTION";
    public const string CliUnknownGame = "CLI_UNKNOWN_GAME";
    public const string ModelParentNotFound = "MODEL_PARENT_NOT_FOUND";
    public const string ModelParentWeightsNotFound = "MODEL_PARENT_WEIGHTS_NOT_FOUND";
    public const string ModelLoadFailed = "MODEL_LOAD_FAILED";
    public const string ModelSaveFailed = "MODEL_SAVE_FAILED";
    public const string ModelHeadShapeMismatch = "MODEL_HEAD_SHAPE_MISMATCH";
    public const string CatalogReadFailed = "CATALOG_READ_FAILED";
    public const string CatalogWriteFailed = "CATALOG_WRITE_FAILED";
    public const string CatalogGameNotRegistered = "CATALOG_GAME_NOT_REGISTERED";
    public const string MetricsReadFailed = "METRICS_READ_FAILED";
    public const string MetricsWriteFailed = "METRICS_WRITE_FAILED";
    public const string MetricsParseFailed = "METRICS_PARSE_FAILED";
    public const string LogReadFailed = "LOG_READ_FAILED";
    public const string LogWriteFailed = "LOG_WRITE_FAILED";
    public const string TrainNonfiniteValue = "TRAIN_NONFINITE_VALUE";
    public const string BenchmarkAlreadyExists = "BENCHMARK_ALREADY_EXISTS";
    public const string BenchmarkWriteFailed = "BENCHMARK_WRITE_FAILED";

    /// <summary>Failed to load or initialize the native Game Boy libretro core.</summary>
    public const string GbCoreLoadFailed = "GB_CORE_LOAD_FAILED";

    /// <summary>The supplied Game Boy ROM file is missing, unreadable, or invalid.</summary>
    public const string GbRomInvalid = "GB_ROM_INVALID";

    /// <summary>Failed to serialize or restore a Game Boy emulator save state.</summary>
    public const string GbSaveStateFailed = "GB_SAVE_STATE_FAILED";

    /// <summary>Failed to read Game Boy emulator memory (for example, WRAM out of bounds).</summary>
    public const string GbMemoryReadFailed = "GB_MEMORY_READ_FAILED";

    /// <summary>Attempted to open a second concurrent libretro Game Boy core instance in the same process.</summary>
    public const string GbConcurrentInstance = "GB_CONCURRENT_INSTANCE";
}
