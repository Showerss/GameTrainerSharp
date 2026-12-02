using GameTrainer.Core;

namespace GameTrainer.GameBoy;

/// <summary>
/// A single joypad input phase executed during a game's boot-to-gameplay sequence.
/// </summary>
/// <param name="Buttons">Joypad button mask to hold during this boot step.</param>
/// <param name="Frames">Number of emulated frames to step while holding <paramref name="Buttons"/>.</param>
public sealed record BootStep(GameBoyButtons Buttons, int Frames);

/// <summary>
/// Decoded game state extracted from Game Boy work RAM (WRAM) at the end of a step or reset.
/// </summary>
/// <param name="Score">Current cumulative score (for example, apples eaten in Snake).</param>
/// <param name="IsGameOver">Whether the game has entered a terminal game-over state.</param>
/// <param name="VectorFeatures">Optional custom vector observation features; when <see langword="null"/>, a default summary vector is produced.</param>
public sealed record GameBoyRamState(int Score, bool IsGameOver, float[]? VectorFeatures = null);

/// <summary>
/// Data-oriented description of a Game Boy game's controls, timing, reward shaping, boot sequence,
/// and WRAM state reader used to drive <see cref="GameBoyEnvironment"/>.
/// </summary>
/// <param name="Id">Stable lowercase game identifier (for example, <c>gb-snake</c>).</param>
/// <param name="DisplayName">Human-readable display name.</param>
/// <param name="Description">Short description of the game and training task.</param>
/// <param name="ActionButtons">Discrete action index to Game Boy joypad button mapping.</param>
/// <param name="ActionNames">Human-readable names matching <paramref name="ActionButtons"/>.</param>
/// <param name="FrameSkip">Total emulated frames advanced per environment step.</param>
/// <param name="ActionHoldFrames">Number of frames within <paramref name="FrameSkip"/> to hold the chosen action button before releasing.</param>
/// <param name="MaxJitterFrames">Maximum random no-op frames stepped after restoring the gameplay-start save state to diversify RNG.</param>
/// <param name="MaxSteps">Maximum steps per episode before truncation.</param>
/// <param name="StarvationLimit">Maximum consecutive steps without a score increase before truncation.</param>
/// <param name="AppleReward">Reward granted per unit of positive score delta.</param>
/// <param name="DeathPenalty">Reward adjustment applied when <see cref="GameBoyRamState.IsGameOver"/> becomes <see langword="true"/>.</param>
/// <param name="StepPenalty">Per-step reward adjustment applied on every step.</param>
/// <param name="BootSequence">Sequence of button presses and waits executed once to advance from ROM boot to active gameplay.</param>
/// <param name="ReadState">Pure function that decodes <see cref="GameBoyRamState"/> from the emulator's WRAM slice.</param>
public sealed record GameBoyGameProfile(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<GameBoyButtons> ActionButtons,
    IReadOnlyList<string> ActionNames,
    int FrameSkip,
    int ActionHoldFrames,
    int MaxJitterFrames,
    int MaxSteps,
    int StarvationLimit,
    float AppleReward,
    float DeathPenalty,
    float StepPenalty,
    IReadOnlyList<BootStep> BootSequence,
    Func<ReadOnlySpan<byte>, GameBoyRamState> ReadState)
{
    /// <summary>
    /// Builds the static <see cref="EnvironmentSpec"/> for this profile using the given visual preprocessing dimensions.
    /// </summary>
    /// <param name="stackSize">Number of consecutive grayscale frames stacked as channels (default 4).</param>
    /// <param name="visualWidth">Downsampled visual observation width in pixels (default 40).</param>
    /// <param name="visualHeight">Downsampled visual observation height in pixels (default 36).</param>
    /// <returns>An <see cref="EnvironmentSpec"/> describing this profile's observation and action shapes.</returns>
    public EnvironmentSpec BuildSpec(int stackSize = 4, int visualWidth = 40, int visualHeight = 36) =>
        new(
            VectorObservationSize: 2,
            VisualChannels: stackSize,
            VisualHeight: visualHeight,
            VisualWidth: visualWidth,
            ActionCount: ActionButtons.Count,
            ActionNames: ActionNames);
}
