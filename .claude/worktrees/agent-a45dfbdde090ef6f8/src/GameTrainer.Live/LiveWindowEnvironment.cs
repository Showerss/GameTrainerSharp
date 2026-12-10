using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Live;

/// <summary>Adapts an injected live-window backend to discrete dual-modal game ticks.</summary>
public sealed class LiveWindowEnvironment : IGameEnvironment
{
    private static readonly TimeSpan ReadRetryInterval = TimeSpan.FromMilliseconds(50);

    private readonly LiveGameProfile _profile;
    private readonly LiveBackend _backend;
    private readonly ILiveTiming _timing;
    private AcceptedTick? _tick;
    private float[]? _vector;
    private VisualFrame? _visual;

    /// <summary>Creates an environment without accessing the game window.</summary>
    public LiveWindowEnvironment(LiveGameProfile profile, LiveBackend backend, ILiveTiming timing)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(timing);
        ArgumentNullException.ThrowIfNull(backend.WindowLocator);
        ArgumentNullException.ThrowIfNull(backend.Capture);
        ArgumentNullException.ThrowIfNull(backend.Input);
        _profile = profile;
        _backend = backend;
        _timing = timing;
    }

    /// <summary>Gets the profile's action and observation shapes.</summary>
    public EnvironmentSpec Spec => _profile.Spec;
    /// <summary>Gets the last accepted state; requires a successful reset.</summary>
    public LiveGameState CurrentState => RequireTick().State;
    /// <summary>Gets the captured frame belonging to the last accepted state.</summary>
    public Frame CurrentFrame => RequireTick().Frame;
    /// <summary>Gets the reader's win classification for the accepted state.</summary>
    public bool IsWin => RequireTick().Win;
    /// <summary>Finds the window anew, sends reset keys and accepts the initial game tick.</summary>
    public void Reset()
    {
        Invalidate();
        try
        {
            var window = ErrorDiagnostic.Run(ErrorCodes.LiveWindowNotFound,
                () => _backend.WindowLocator.Find(_profile.WindowTitleContains));
            SendSequence(window, _profile.Reset, _profile.ResetSettle);
            var (frame, state) = ReadAcceptedFrame(window, null, null);
            var done = RunReader(() => _profile.Reader.IsTerminated(state));
            var win = RunReader(() => _profile.Reader.IsWin(state));
            _tick = new(window, frame, state, 0, done, win);
        }
        catch (Exception error) when (ErrorDiagnostic.AnnotateOperational(error, null,
            ("windowTitle", _profile.WindowTitleContains), ("liveOperation", "reset")))
        {
            throw;
        }
    }
    /// <summary>Executes a discrete action and accepts its outcome, or requires reset on failure.</summary>
    public StepOutcome Step(int actionIndex)
    {
        if (actionIndex < 0 || actionIndex >= Spec.ActionCount)
            throw new ArgumentOutOfRangeException(nameof(actionIndex), actionIndex,
                $"Valid action indices are 0..{Spec.ActionCount - 1}.");
        var previous = RequireTick();
        if (previous.Done)
            throw new InvalidOperationException("The episode is done; reset is required before stepping.");

        Invalidate();
        try
        {
            SendSequence(previous.Window, _profile.Actions[actionIndex], _profile.ActionSettle);
            var (frame, state) = ReadAcceptedFrame(previous.Window, previous.State, actionIndex);
            var reward = RunReader(() => _profile.Reader.GetReward(previous.State, state));
            var terminated = RunReader(() => _profile.Reader.IsTerminated(state));
            var win = RunReader(() => _profile.Reader.IsWin(state));
            var steps = previous.Steps + 1;
            var truncated = !terminated && steps >= _profile.MaxSteps;
            var outcome = new StepOutcome(reward, terminated, truncated, steps);
            _tick = new(previous.Window, frame, state, steps, outcome.Done, win);
            return outcome;
        }
        catch (Exception error) when (ErrorDiagnostic.AnnotateOperational(error, null,
            ("windowTitle", _profile.WindowTitleContains), ("liveOperation", "step"),
            ("actionIndex", actionIndex), ("liveStep", previous.Steps + 1)))
        {
            throw;
        }
    }
    /// <summary>Gets a lazily cached vector for the accepted tick; visual-only profiles are unsupported.</summary>
    public float[] GetVectorObservation()
    {
        var tick = RequireTick();
        if (Spec.VectorObservationSize == 0)
            throw ErrorDiagnostic.Annotate(
                new NotSupportedException("This profile does not support vector observations (vector size is zero)."),
                ErrorCodes.ObsModalityUnsupported, ("windowTitle", _profile.WindowTitleContains));
        if (_vector is not null)
            return _vector;
        var vector = RunReader(() => _profile.Reader.EncodeVector(tick.State));
        if (vector.Length != Spec.VectorObservationSize)
            throw ErrorDiagnostic.Annotate(new InvalidOperationException(
                $"Reader returned vector length {vector.Length}; expected {Spec.VectorObservationSize}."),
                ErrorCodes.ObsVectorSizeMismatch, ("actualLength", vector.Length),
                ("expectedLength", Spec.VectorObservationSize), ("windowTitle", _profile.WindowTitleContains));
        _vector = vector;
        return vector;
    }
    /// <summary>Gets a lazily cached RGB projection of the accepted tick's captured frame.</summary>
    public VisualFrame GetVisualObservation()
    {
        var tick = RequireTick();
        if (_visual is not null)
            return _visual;
        var region = RunReader(() => _profile.Reader.GetVisualRegion(tick.State));
        _visual = VisualObservationBuilder.Build(tick.Frame, region, Spec);
        return _visual;
    }

    private AcceptedTick RequireTick()
    {
        if (_tick is null)
            throw new InvalidOperationException(
                "A successful reset is required before accessing or stepping the game.");
        return _tick;
    }

    private void Invalidate()
    {
        _tick = null;
        _vector = null;
        _visual = null;
    }

    private void SendSequence(GameWindow window, IReadOnlyList<KeyStep> sequence, TimeSpan finalSettle)
    {
        ErrorDiagnostic.Run(ErrorCodes.LiveFocusFailed, () => _backend.Input.Focus(window),
            ("windowHandle", window.Handle));
        ErrorDiagnostic.Run(ErrorCodes.LiveInputFailed, () =>
        {
            foreach (var step in sequence)
                SendStep(step);
            _timing.Delay(finalSettle);
        }, ("windowHandle", window.Handle));
    }

    private void SendStep(KeyStep step)
    {
        ErrorDiagnostic.Run(ErrorCodes.LiveInputFailed, () => PressKey(step),
            ("key", step.Key), ("modifier", step.Modifier));
        if (step.SettleAfter is TimeSpan delay)
            _timing.Delay(delay);
    }

    private void PressKey(KeyStep step)
    {
        if (step.Modifier is Key modifier)
            _backend.Input.Chord(modifier, step.Key);
        else
            _backend.Input.Tap(step.Key);
    }

    private (Frame Frame, LiveGameState State) ReadAcceptedFrame(
        GameWindow window, LiveGameState? previous, int? actionIndex)
    {
        var started = _timing.Elapsed;
        var attempts = 0;
        while (true)
        {
            var frame = CaptureFrame(window);
            attempts++;
            try
            {
                return (frame, _profile.Reader.Read(frame, previous, actionIndex));
            }
            catch (UnreadableFrameException error)
            {
                if (!TryWaitBeforeRetry(started))
                {
                    AnnotateTimeout(error, started, attempts);
                    throw;
                }
            }
            catch (BoardNotFoundException error)
            {
                ErrorDiagnostic.Annotate(error, ErrorCodes.LiveBoardNotFound,
                    ("frameWidth", frame.Width), ("frameHeight", frame.Height));
                throw;
            }
            catch (Exception error) when (ErrorDiagnostic.AnnotateOperational(error, ErrorCodes.LiveReadFailed,
                ("frameWidth", frame.Width), ("frameHeight", frame.Height)))
            {
                throw;
            }
        }
    }

    private Frame CaptureFrame(GameWindow window)
    {
        try
        {
            return ErrorDiagnostic.Run(ErrorCodes.LiveCaptureFailed,
                () => _backend.Capture.Capture(window), ("windowHandle", window.Handle));
        }
        catch (Exception error) when (error is UnreadableFrameException or BoardNotFoundException)
        {
            ErrorDiagnostic.Annotate(error, ErrorCodes.LiveCaptureFailed, ("windowHandle", window.Handle));
            throw;
        }
    }

    /// <summary>Waits briefly for the next read attempt; false means the read timeout has been exhausted.</summary>
    private bool TryWaitBeforeRetry(TimeSpan started)
    {
        var remaining = _profile.ReadTimeout - (_timing.Elapsed - started);
        if (remaining <= TimeSpan.Zero)
            return false;
        var wait = ReadRetryInterval;
        if (remaining < wait)
            wait = remaining;
        ErrorDiagnostic.Run(ErrorCodes.LiveReadFailed, () => _timing.Delay(wait), ("readStage", "retryWait"));
        return _timing.Elapsed - started < _profile.ReadTimeout;
    }

    private void AnnotateTimeout(UnreadableFrameException error, TimeSpan started, int attempts) =>
        ErrorDiagnostic.Annotate(error, ErrorCodes.LiveReadTimeout,
            ("elapsedMs", (_timing.Elapsed - started).TotalMilliseconds),
            ("timeoutMs", _profile.ReadTimeout.TotalMilliseconds), ("attempts", attempts));

    private static T RunReader<T>(Func<T> read)
    {
        try
        {
            return ErrorDiagnostic.Run(ErrorCodes.LiveReadFailed, read);
        }
        catch (Exception error) when (error is BoardNotFoundException or UnreadableFrameException)
        {
            var code = ErrorCodes.LiveReadFailed;
            if (error is BoardNotFoundException)
                code = ErrorCodes.LiveBoardNotFound;
            ErrorDiagnostic.Annotate(error, code);
            throw;
        }
    }

    private sealed record AcceptedTick(
        GameWindow Window, Frame Frame, LiveGameState State, int Steps, bool Done, bool Win);
}
