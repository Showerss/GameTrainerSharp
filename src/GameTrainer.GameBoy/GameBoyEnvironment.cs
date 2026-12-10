using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.GameBoy;

/// <summary>
/// Reusable <see cref="IGameEnvironment"/> adapter that drives an <see cref="IGameBoyCore"/>
/// using a data-only <see cref="GameBoyGameProfile"/>, handling boot-to-gameplay save-state capture,
/// fast save-state resets drawn from a range of start layouts with optional frame jitter, frame-skip stepping,
/// WRAM delta rewards, and visual frame stacking.
/// </summary>
public sealed class GameBoyEnvironment : IGameEnvironment, IDisposable
{
    private readonly IGameBoyCore _core;
    private readonly GameBoyGameProfile _profile;
    private readonly byte[] _romBytes;
    private readonly Random _rng;
    private readonly FramePreprocessor _preprocessor;
    private readonly byte[] _rawRgb24Frame = new byte[IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight * 3];

    private readonly StartLayoutRange _layouts;

    private byte[][]? _gameplayStartStates;
    private GameBoyRamState? _currentRamState;
    private VisualFrame? _currentVisual;
    private int _lastScore;
    private bool _isGameOver;
    private int _steps;
    private int _stepsSinceLastScore;
    private bool _hasReset;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="GameBoyEnvironment"/> for the given emulator core, profile, and ROM image.
    /// </summary>
    /// <param name="core">Headless Game Boy emulator core instance owned and disposed by this environment.</param>
    /// <param name="profile">Game profile defining actions, timing, rewards, boot sequence, and WRAM decoding.</param>
    /// <param name="romBytes">Raw Game Boy ROM bytes to load into <paramref name="core"/> on first reset.</param>
    /// <param name="rng">Optional random number generator for post-reset jitter frames.</param>
    /// <param name="stackSize">Number of consecutive grayscale frames stacked along the channel dimension
    /// (default 4).</param>
    /// <param name="layouts">Start layouts to draw from on each reset (default <see cref="StartLayoutRange.Single"/>);
    /// ranges beyond layout <c>0</c> require a profile <see cref="GameBoyGameProfile.LayoutAdvanceSequence"/>.</param>
    public GameBoyEnvironment(
        IGameBoyCore core,
        GameBoyGameProfile profile,
        byte[] romBytes,
        Random? rng = null,
        int stackSize = 4,
        StartLayoutRange? layouts = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(romBytes);

        if (romBytes.Length == 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentException("ROM bytes must not be empty.", nameof(romBytes)),
                ErrorCodes.GbRomInvalid,
                ("profileId", profile.Id),
                ("romLength", 0));
        }

        if (profile.ActionButtons.Count == 0)
        {
            throw new ArgumentException("Profile must define at least one action button.", nameof(profile));
        }

        if (profile.ActionButtons.Count != profile.ActionNames.Count)
        {
            throw new ArgumentException(
                $"Profile ActionButtons count ({profile.ActionButtons.Count}) must match " +
                $"ActionNames count ({profile.ActionNames.Count}).",
                nameof(profile));
        }

        if (profile.FrameSkip <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), profile.FrameSkip, "FrameSkip must be positive.");
        }

        if (profile.ActionHoldFrames < 0 || profile.ActionHoldFrames > profile.FrameSkip)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile),
                profile.ActionHoldFrames,
                $"ActionHoldFrames must be between 0 and FrameSkip ({profile.FrameSkip}).");
        }

        if (profile.MaxJitterFrames < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile), profile.MaxJitterFrames, "MaxJitterFrames cannot be negative.");
        }

        if (profile.MaxSteps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), profile.MaxSteps, "MaxSteps must be positive.");
        }

        if (profile.StarvationLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile), profile.StarvationLimit, "StarvationLimit must be positive.");
        }

        var layoutRange = layouts ?? StartLayoutRange.Single;
        if (layoutRange.First < 0 || layoutRange.Count <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(layouts),
                layoutRange,
                "Start layout range must have First >= 0 and Count > 0.");
        }

        if (!profile.SupportsMultipleLayouts && layoutRange != StartLayoutRange.Single)
        {
            throw new ArgumentOutOfRangeException(
                nameof(layouts),
                layoutRange,
                $"Profile '{profile.Id}' defines no LayoutAdvanceSequence, " +
                "so only the single start layout 0 is available.");
        }

        _core = core;
        _profile = profile;
        _layouts = layoutRange;
        _romBytes = (byte[])romBytes.Clone();
        _rng = rng ?? new Random();
        _preprocessor = new FramePreprocessor(stackSize, pixelIntensity: profile.PixelIntensity);
        Spec = profile.BuildSpec(stackSize, _preprocessor.TargetWidth, _preprocessor.TargetHeight);
    }

    /// <summary>Gets the static observation and action specification for this environment.</summary>
    public EnvironmentSpec Spec { get; }

    /// <summary>Gets the most recently captured native 160x144 RGB24 framebuffer bytes.</summary>
    public ReadOnlySpan<byte> LastRawRgb24Frame => _rawRgb24Frame;

    /// <summary>Gets the latest score read from WRAM during the current episode.</summary>
    public int LastScore => _lastScore;

    /// <summary>Gets the absolute start-layout index restored by the most recent <see cref="Reset"/>.</summary>
    public int CurrentStartLayout { get; private set; }

    /// <summary>
    /// Resets the environment to the start of gameplay. On the first call, loads the ROM, executes
    /// the profile's boot sequence, and snapshots the gameplay-start save state; on every call, restores
    /// that snapshot, applies random jitter frames, reads initial WRAM state, and resets the visual frame stack.
    /// </summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _gameplayStartStates ??= BuildGameplayStartStates();

        var layoutOffset = _layouts.Count > 1 ? _rng.Next(_layouts.Count) : 0;
        CurrentStartLayout = _layouts.First + layoutOffset;
        RestoreStartSaveState(_gameplayStartStates[layoutOffset]);

        var jitterFrames = _profile.MaxJitterFrames > 0
            ? _rng.Next(0, _profile.MaxJitterFrames + 1)
            : 0;
        _core.SetButtons(GameBoyButtons.None);
        for (var f = 0; f < jitterFrames; f++)
        {
            _core.StepFrame();
        }

        var initialState = ReadRamState();
        _core.CopyFramebufferRgb24(_rawRgb24Frame);
        _currentVisual = _preprocessor.Reset(_rawRgb24Frame);
        _currentRamState = initialState;
        _lastScore = initialState.Score;
        _isGameOver = initialState.IsGameOver;
        _steps = 0;
        _stepsSinceLastScore = 0;
        _hasReset = true;
    }

    /// <summary>
    /// Executes one discrete action over <see cref="GameBoyGameProfile.FrameSkip"/> emulated frames,
    /// computes score-delta and death/step rewards, updates the visual frame stack, and checks
    /// termination and starvation/max-step truncation.
    /// </summary>
    /// <param name="actionIndex">Zero-based discrete action index in <c>0..Spec.ActionCount - 1</c>.</param>
    /// <returns>The step outcome with <see cref="StepOutcome.ReachedGoal"/> explicitly set to
    /// <see langword="false"/>.</returns>
    public StepOutcome Step(int actionIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (actionIndex < 0 || actionIndex >= _profile.ActionButtons.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(actionIndex),
                actionIndex,
                $"Valid action indices are 0..{_profile.ActionButtons.Count - 1}.");
        }

        if (!_hasReset)
        {
            throw new InvalidOperationException("Reset must be called before stepping the environment.");
        }

        var button = _profile.ActionButtons[actionIndex];
        if (_profile.ActionHoldFrames > 0)
        {
            _core.SetButtons(button);
            for (var f = 0; f < _profile.ActionHoldFrames; f++)
            {
                _core.StepFrame();
            }
        }

        var releaseFrames = _profile.FrameSkip - _profile.ActionHoldFrames;
        if (releaseFrames > 0)
        {
            _core.SetButtons(GameBoyButtons.None);
            for (var f = 0; f < releaseFrames; f++)
            {
                _core.StepFrame();
            }
        }

        var current = ReadRamState();
        var deltaScore = Math.Max(0, current.Score - _lastScore);
        _lastScore = current.Score;
        _isGameOver = current.IsGameOver;
        _steps++;

        if (deltaScore > 0)
        {
            _stepsSinceLastScore = 0;
        }
        else
        {
            _stepsSinceLastScore++;
        }

        var reward = deltaScore * _profile.AppleReward
            + (current.IsGameOver ? _profile.DeathPenalty : 0f)
            + _profile.StepPenalty;

        var terminated = current.IsGameOver;
        var starvation = _stepsSinceLastScore >= _profile.StarvationLimit;
        var truncated = !terminated && (_steps >= _profile.MaxSteps || starvation);

        _core.CopyFramebufferRgb24(_rawRgb24Frame);
        _currentVisual = _preprocessor.Push(_rawRgb24Frame);
        _currentRamState = current;

        return new StepOutcome(reward, terminated, truncated, _steps, ReachedGoal: false);
    }

    /// <summary>
    /// Returns the current vector observation from <see cref="GameBoyRamState.VectorFeatures"/>,
    /// or the default <c>[LastScore / 100f, isAlive]</c> vector when no custom features are provided.
    /// </summary>
    public float[] GetVectorObservation()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_hasReset || _currentRamState is null)
        {
            throw new InvalidOperationException("Reset must be called before reading observations.");
        }

        return _currentRamState.VectorFeatures is { } features
            ? (float[])features.Clone()
            : [_lastScore / 100f, _isGameOver ? 0f : 1f];
    }

    /// <summary>
    /// Returns the current stacked grayscale <see cref="VisualFrame"/> in CHW layout.
    /// </summary>
    public VisualFrame GetVisualObservation()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_hasReset || _currentVisual is null)
        {
            throw new InvalidOperationException("Reset must be called before reading observations.");
        }

        return _currentVisual;
    }

    /// <summary>Disposes the underlying <see cref="IGameBoyCore"/> instance.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _core.Dispose();
    }

    private byte[][] BuildGameplayStartStates()
    {
        ErrorDiagnostic.Run(
            ErrorCodes.GbRomInvalid,
            () => _core.LoadRom(_romBytes),
            ("profileId", _profile.Id),
            ("romLength", _romBytes.Length));

        RunInputSequence(_profile.BootSequence);

        var lastLayout = _layouts.First + _layouts.Count - 1;
        var states = new byte[_layouts.Count][];
        for (var layout = 0; layout <= lastLayout; layout++)
        {
            if (layout > 0)
            {
                RunInputSequence(_profile.LayoutAdvanceSequence!);
            }

            if (layout < _layouts.First)
            {
                continue;
            }

            if (_profile.GameplayStartSequence is not { Count: > 0 } startSequence)
            {
                states[layout - _layouts.First] = CaptureStartSaveState();
                continue;
            }

            var preGameplayState = layout < lastLayout ? CaptureStartSaveState() : null;
            RunInputSequence(startSequence);
            states[layout - _layouts.First] = CaptureStartSaveState();
            if (preGameplayState is not null)
            {
                RestoreStartSaveState(preGameplayState);
            }
        }

        return states;
    }

    private void RunInputSequence(IReadOnlyList<BootStep> steps)
    {
        foreach (var step in steps)
        {
            _core.SetButtons(step.Buttons);
            for (var f = 0; f < step.Frames; f++)
            {
                _core.StepFrame();
            }
        }

        _core.SetButtons(GameBoyButtons.None);
    }

    private byte[] CaptureStartSaveState()
    {
        byte[] state;
        try
        {
            state = _core.SaveState();
        }
        catch (Exception ex) when (ErrorDiagnostic.IsOperational(ex))
        {
            throw ErrorDiagnostic.Annotate(
                ex,
                ErrorCodes.GbSaveStateFailed,
                ("profileId", _profile.Id),
                ("operation", "save"));
        }

        if (state is null || state.Length == 0)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException("Emulator core returned an empty save-state buffer."),
                ErrorCodes.GbSaveStateFailed,
                ("profileId", _profile.Id),
                ("operation", "save"),
                ("stateLength", state?.Length ?? 0));
        }

        return state;
    }

    private void RestoreStartSaveState(byte[] state)
    {
        try
        {
            _core.LoadState(state);
        }
        catch (Exception ex) when (ErrorDiagnostic.IsOperational(ex))
        {
            throw ErrorDiagnostic.Annotate(
                ex,
                ErrorCodes.GbSaveStateFailed,
                ("profileId", _profile.Id),
                ("operation", "load"),
                ("stateLength", state.Length));
        }
    }

    private GameBoyRamState ReadRamState()
    {
        var wramLength = -1;
        try
        {
            var wram = _core.ReadWram();
            wramLength = wram.Length;
            return _profile.ReadState(wram);
        }
        catch (Exception ex) when (ErrorDiagnostic.Code(ex) == ErrorCodes.GbMemoryReadFailed)
        {
            throw;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException
                                       or ArgumentException or InvalidOperationException)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Failed to read Game Boy WRAM state for profile '{_profile.Id}' (WRAM length: {wramLength}).",
                    ex),
                ErrorCodes.GbMemoryReadFailed,
                ("profileId", _profile.Id),
                ("wramLength", wramLength));
        }
    }
}
