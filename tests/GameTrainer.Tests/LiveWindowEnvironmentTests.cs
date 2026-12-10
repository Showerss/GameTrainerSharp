using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Live;

namespace GameTrainer.Tests;

public class LiveWindowEnvironmentTests
{
    [Fact]
    public void Construction_is_lazy_and_rejects_missing_dependencies()
    {
        var rig = new Rig();
        Assert.Equal(6, rig.Environment.Spec.ActionCount);
        Assert.Empty(rig.Events);
        Assert.Equal(0, rig.ElapsedReads);
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(null!, rig.Backend, rig));
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(rig.Profile, null!, rig));
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(rig.Profile, rig.Backend, null!));
        Assert.Throws<ArgumentNullException>(
            () => new LiveWindowEnvironment(rig.Profile, rig.Backend with { Input = null! }, rig));
        Assert.Throws<ArgumentNullException>(
            () => new LiveWindowEnvironment(rig.Profile, rig.Backend with { Capture = null! }, rig));
        Assert.Throws<ArgumentNullException>(
            () => new LiveWindowEnvironment(rig.Profile, rig.Backend with { WindowLocator = null! }, rig));
    }

    [Fact]
    public void Reset_orders_chord_delays_activation_and_capture_then_starts_at_step_one()
    {
        var rig = new Rig();
        rig.Environment.Reset();
        Assert.Equal(new[] { "find:Fake game", "focus:1", "chord:Control:O", "delay:10",
            "tap:P", "delay:20", "capture:30", "read" }, rig.Events);
        Assert.Equal(new State(0, 0), rig.Environment.CurrentState);
        Assert.Same(rig.Captured[0], rig.Environment.CurrentFrame);
        Assert.Null(rig.Reads[0].Previous);
        Assert.Null(rig.Reads[0].Action);
        Assert.Equal(1, rig.Environment.Step(0).Steps);
    }

    [Theory]
    [InlineData(0, "tap:W")]
    [InlineData(5, "chord:Control:P")]
    public void Step_maps_action_and_publishes_hand_derived_reward(int action, string send)
    {
        var rig = new Rig();
        rig.Environment.Reset();
        var previous = rig.Environment.CurrentState;
        rig.Events.Clear();
        var outcome = rig.Environment.Step(action);
        Assert.Equal(new[] { "focus:1", send, "delay:5", "delay:15", "capture:50", "read" }, rig.Events);
        Assert.Equal(new StepOutcome(7, false, false, 1), outcome);
        Assert.Same(previous, rig.Reads[1].Previous);
        Assert.Equal(action, rig.Reads[1].Action);
        Assert.Equal(new State(7, 1), rig.Environment.CurrentState);
    }

    [Fact]
    public void Both_observations_are_lazy_cached_and_preserve_earlier_tick_values()
    {
        var rig = new Rig();
        rig.Environment.Reset();
        Assert.Equal(0, rig.RegionCalls);
        var vector = rig.Environment.GetVectorObservation();
        Assert.Equal(new float[] { 0, 0 }, vector);
        Assert.Equal(0, rig.RegionCalls);
        var visual = rig.Environment.GetVisualObservation();
        Assert.Equal(new float[] { 0, 0, 0 }, visual.Pixels);
        Assert.Same(vector, rig.Environment.GetVectorObservation());
        Assert.Same(visual, rig.Environment.GetVisualObservation());
        Assert.Equal(1, rig.EncoderCalls);
        Assert.Equal(1, rig.RegionCalls);
        Assert.Single(rig.Captured);

        rig.Environment.Step(0);
        var nextVisual = rig.Environment.GetVisualObservation();
        var nextVector = rig.Environment.GetVectorObservation();
        Assert.Equal(new float[] { 7, 1 }, nextVector);
        Assert.Equal(new float[] { 7f / 255, 0, 7f / 255 }, nextVisual.Pixels);
        Assert.Equal(new float[] { 0, 0 }, vector);
        Assert.Equal(new float[] { 0, 0, 0 }, visual.Pixels);
        Assert.NotSame(vector, nextVector);
        Assert.NotSame(visual, nextVisual);
        Assert.Equal(2, rig.Captured.Count);
        Assert.Equal(2, rig.EncoderCalls);
        Assert.Equal(2, rig.RegionCalls);
    }

    [Fact]
    public void Visual_only_profile_never_calls_unsupported_encoder()
    {
        var rig = new Rig(vectorSize: 0);
        rig.Environment.Reset();
        Assert.Equal(new float[] { 0, 0, 0 }, rig.Environment.GetVisualObservation().Pixels);
        var error = Assert.Throws<NotSupportedException>(() => rig.Environment.GetVectorObservation());
        Assert.Equal("OBS_MODALITY_UNSUPPORTED", ErrorDiagnostic.Code(error));
        Assert.Contains("vector", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, rig.EncoderCalls);
    }

    [Fact]
    public void Wrong_vector_length_is_rejected_without_losing_accepted_pixels()
    {
        var rig = new Rig(vectorSize: 3);
        rig.Environment.Reset();
        var error = Assert.Throws<InvalidOperationException>(() => rig.Environment.GetVectorObservation());
        Assert.Equal("OBS_VECTOR_SIZE_MISMATCH", ErrorDiagnostic.Code(error));
        Assert.Equal(2, error.Data["GameTrainer.Context.actualLength"]);
        Assert.Equal(3, error.Data["GameTrainer.Context.expectedLength"]);
        Assert.Contains("3", error.Message);
        Assert.Contains("2", error.Message);
        Assert.Equal(new float[] { 0, 0, 0 }, rig.Environment.GetVisualObservation().Pixels);
    }

    [Fact]
    public void Missing_window_preserves_locator_diagnostic_without_input()
    {
        var rig = new Rig { FailureStage = "find" };
        var error = Assert.Throws<InvalidOperationException>(() => rig.Environment.Reset());
        Assert.Equal("LIVE_WINDOW_NOT_FOUND", ErrorDiagnostic.Code(error));
        Assert.Equal("reset", error.Data["GameTrainer.Context.liveOperation"]);
        Assert.Contains("Fake game", error.Message);
        Assert.Equal(new[] { "find:Fake game" }, rig.Events);
        AssertUnavailable(rig);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Focus_failure_sends_no_keys_and_invalidates_tick(bool step)
    {
        var rig = new Rig();
        rig.Environment.Reset();
        rig.Events.Clear();
        rig.FailureStage = "focus";
        var error = Assert.Throws<InvalidOperationException>(() => Operate(rig, step));
        Assert.Equal("LIVE_FOCUS_FAILED", ErrorDiagnostic.Code(error));
        Assert.Equal(step ? "step" : "reset", error.Data["GameTrainer.Context.liveOperation"]);
        if (step)
            Assert.Equal(0, error.Data["GameTrainer.Context.actionIndex"]);
        Assert.DoesNotContain(
            rig.Events, e => e.StartsWith("tap:") || e.StartsWith("chord:") || e.StartsWith("capture:"));
        AssertUnavailable(rig);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void Invalid_action_has_no_side_effects_and_preserves_valid_tick(int action)
    {
        var rig = new Rig();
        rig.Environment.Reset();
        var state = rig.Environment.CurrentState;
        var vector = rig.Environment.GetVectorObservation();
        rig.Events.Clear();
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Environment.Step(action));
        Assert.Contains("0", error.Message);
        Assert.Contains("5", error.Message);
        Assert.Empty(rig.Events);
        Assert.Same(state, rig.Environment.CurrentState);
        Assert.Same(vector, rig.Environment.GetVectorObservation());
        Assert.Equal(1, rig.Environment.Step(0).Steps);
    }

    [Fact]
    public void Step_before_reset_requires_reset_without_side_effects()
    {
        var rig = new Rig();
        AssertResetRequired(() => rig.Environment.Step(0));
        Assert.Empty(rig.Events);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, true, false)]
    public void Cap_respects_terminal_precedence_and_distinguishes_win_from_loss(
        bool terminal, bool win, bool terminated, bool truncated)
    {
        var rig = new Rig(maxSteps: 1) { TerminalAt = terminal ? 7 : int.MaxValue, Win = win };
        rig.Environment.Reset();
        var outcome = rig.Environment.Step(0);
        Assert.Equal(new StepOutcome(7, terminated, truncated, 1), outcome);
        Assert.Equal(win, rig.Environment.IsWin);
        Assert.Equal(new float[] { 7, 1 }, rig.Environment.GetVectorObservation());
        Assert.Equal(7f / 255, rig.Environment.GetVisualObservation().Pixels[0]);
        rig.Events.Clear();
        AssertResetRequired(() => rig.Environment.Step(0));
        Assert.Empty(rig.Events);
        rig.Environment.Reset();
        Assert.Equal("find:Fake game", rig.Events[0]);
        Assert.Equal("focus:2", rig.Events[1]);
        Assert.Equal(1, rig.Environment.Step(0).Steps);
    }

    [Fact]
    public void Reset_already_terminal_requires_another_reset_before_input()
    {
        var rig = new Rig { TerminalAt = 0 };
        rig.Environment.Reset();
        rig.Events.Clear();
        AssertResetRequired(() => rig.Environment.Step(0));
        Assert.Empty(rig.Events);
        Assert.Equal(new float[] { 0, 0 }, rig.Environment.GetVectorObservation());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unreadable_retry_reuses_previous_and_action_without_advancing_twice(bool step)
    {
        var rig = new Rig();
        LiveGameState? previous = null;
        if (step)
        {
            rig.Environment.Reset();
            previous = rig.Environment.CurrentState;
        }
        rig.Events.Clear();
        var first = Pixel(3);
        var accepted = Pixel(7);
        rig.Frames.Enqueue(first);
        rig.Frames.Enqueue(accepted);
        rig.ReadFailures.Enqueue(new UnreadableFrameException("cell (2,3) ambiguous"));
        var transient = (UnreadableFrameException)rig.ReadFailures.Peek();
        Operate(rig, step);
        Assert.Null(ErrorDiagnostic.Code(transient));
        Assert.Same(accepted, rig.Environment.CurrentFrame);
        Assert.Equal(new State(7, step ? 1 : 0), rig.Environment.CurrentState);
        var attempts = rig.Reads.TakeLast(2).ToArray();
        Assert.All(attempts, read => Assert.Same(previous, read.Previous));
        Assert.All(attempts, read => Assert.Equal(step ? 0 : (int?)null, read.Action));
        Assert.Contains("delay:50", rig.Events);
        Assert.Equal(1, rig.Events.Count(e => e.StartsWith(step ? "tap:W" : "chord:Control:O")));
    }

    [Theory]
    [InlineData(100, 2, 130)]
    [InlineData(125, 3, 155)]
    public void Permanent_unreadability_stops_at_deadline_and_preserves_last_diagnostic(
        int timeout, int captures, int elapsed)
    {
        var cause = new Exception("pixel cause");
        var error = new UnreadableFrameException("cell (2,3) ambiguous", cause);
        var rig = new Rig(timeoutMs: timeout) { PersistentReadFailure = error };
        rig.ReadFailures.Enqueue(new UnreadableFrameException("earlier cell (0,0)"));
        Assert.Same(error, Assert.Throws<UnreadableFrameException>(() => rig.Environment.Reset()));
        Assert.Equal("LIVE_READ_TIMEOUT", ErrorDiagnostic.Code(error));
        Assert.Equal(captures, error.Data["GameTrainer.Context.attempts"]);
        Assert.Equal((double)(elapsed - 30), error.Data["GameTrainer.Context.elapsedMs"]);
        Assert.Same(cause, error.InnerException);
        Assert.Equal(captures, rig.Captured.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(elapsed), rig.Elapsed);
        Assert.DoesNotContain($"capture:{elapsed}", rig.Events);
        if (timeout == 125)
            Assert.Equal("delay:25", rig.Events[^1]);
        AssertUnavailable(rig);
    }

    [Fact]
    public void Capture_read_cost_consumes_timeout_without_an_extra_capture()
    {
        var error = new UnreadableFrameException("cell (1,0)");
        var rig = new Rig(timeoutMs: 125)
        {
            PersistentReadFailure = error,
            CaptureCostMs = 75,
            ReadCostMs = 50
        };
        Assert.Same(error, Assert.Throws<UnreadableFrameException>(() => rig.Environment.Reset()));
        Assert.Single(rig.Captured);
        Assert.Equal(TimeSpan.FromMilliseconds(155), rig.Elapsed);
        Assert.DoesNotContain("delay:50", rig.Events);
    }

    [Fact]
    public void Failed_retry_wait_reports_reader_stage_without_replaying_input()
    {
        var original = new InvalidOperationException("retry wait failed");
        var rig = new Rig { RetryDelayFailure = original };
        rig.ReadFailures.Enqueue(new UnreadableFrameException("animation"));
        Assert.Same(original, Assert.Throws<InvalidOperationException>(() => rig.Environment.Reset()));
        Assert.Equal("LIVE_READ_FAILED", ErrorDiagnostic.Code(original));
        Assert.Equal("reset", original.Data["GameTrainer.Context.liveOperation"]);
        Assert.Single(rig.Captured);
        Assert.Equal(1, rig.Events.Count(e => e.StartsWith("chord:")));
        AssertUnavailable(rig);
    }

    [Theory]
    [InlineData("board")]
    [InlineData("generic")]
    [InlineData("capture-unreadable")]
    public void Only_reader_unreadability_is_retried(string failure)
    {
        var rig = new Rig();
        Exception error = failure == "board" ? new BoardNotFoundException("board absent")
            : failure == "capture-unreadable" ? new UnreadableFrameException("capture failed")
            : new InvalidOperationException("reader failed");
        if (failure == "capture-unreadable")
            rig.CaptureFailure = error;
        else
            rig.PersistentReadFailure = error;
        Assert.Same(error, Record.Exception(() => rig.Environment.Reset()));
        Assert.Equal(failure == "board" ? "LIVE_BOARD_NOT_FOUND"
            : failure == "capture-unreadable" ? "LIVE_CAPTURE_FAILED" : "LIVE_READ_FAILED",
            ErrorDiagnostic.Code(error));
        Assert.Equal(1, rig.Events.Count(e => e.StartsWith("capture:")));
        Assert.DoesNotContain("delay:50", rig.Events);
        AssertUnavailable(rig);
    }

    [Theory]
    [InlineData(false, "find")]
    [InlineData(false, "tap")]
    [InlineData(false, "delay")]
    [InlineData(false, "capture")]
    [InlineData(false, "read")]
    [InlineData(false, "terminal")]
    [InlineData(false, "win")]
    [InlineData(true, "tap")]
    [InlineData(true, "delay")]
    [InlineData(true, "capture")]
    [InlineData(true, "read")]
    [InlineData(true, "reward")]
    [InlineData(true, "terminal")]
    [InlineData(true, "win")]
    public void Failed_operation_invalidates_all_data_and_successful_reset_recovers(bool step, string stage)
    {
        var rig = new Rig();
        rig.Environment.Reset();
        rig.Environment.Step(0);
        var oldVector = rig.Environment.GetVectorObservation();
        var oldVisual = rig.Environment.GetVisualObservation();
        rig.FailureStage = stage;
        var error = Assert.Throws<InvalidOperationException>(() => Operate(rig, step));
        Assert.Equal(stage is "tap" or "delay" ? "LIVE_INPUT_FAILED"
            : stage == "capture" ? "LIVE_CAPTURE_FAILED"
            : stage == "find" ? "LIVE_WINDOW_NOT_FOUND" : "LIVE_READ_FAILED",
            ErrorDiagnostic.Code(error));
        AssertUnavailable(rig);
        rig.FailureStage = null;
        rig.Environment.Reset();
        Assert.Equal(new float[] { 0, 0 }, rig.Environment.GetVectorObservation());
        Assert.Equal(new float[] { 0, 0, 0 }, rig.Environment.GetVisualObservation().Pixels);
        Assert.Equal(1, rig.Environment.Step(0).Steps);
        Assert.Equal(new float[] { 7, 1 }, oldVector);
        Assert.Equal(7f / 255, oldVisual.Pixels[0]);
    }

    [Fact]
    public void Null_input_keeps_observable_board_unchanged_while_real_input_moves_it()
    {
        var rig = new Rig();
        IGameEnvironment active = rig.Environment;
        active.Reset();
        Assert.Equal(7, active.Step(0).Reward);
        Assert.Equal(7, rig.Board);
        IGameEnvironment passive = new LiveWindowEnvironment(rig.Profile,
            rig.Backend with { Input = new NullInputSender() }, rig);
        passive.Reset();
        Assert.Equal(0, passive.Step(0).Reward);
        Assert.Equal(7, rig.Board);
        Assert.Equal(7, passive.GetVectorObservation()[0]);
    }

    [Fact]
    public void Frozen_capture_keeps_observations_fixed_even_when_input_moves_board()
    {
        var rig = new Rig();
        rig.Environment.Reset();
        Assert.Equal(7, rig.Environment.Step(0).Reward);
        IGameEnvironment frozen = new LiveWindowEnvironment(rig.Profile,
            rig.Backend with { Capture = new FrozenCapture(Pixel(2)) }, rig);
        frozen.Reset();
        Assert.Equal(0, frozen.Step(0).Reward);
        Assert.Equal(7, rig.Board);
        Assert.Equal(2, frozen.GetVectorObservation()[0]);
        Assert.Equal(2f / 255, frozen.GetVisualObservation().Pixels[0]);
    }

    private static void Operate(Rig rig, bool step)
    {
        if (step) rig.Environment.Step(0);
        else rig.Environment.Reset();
    }

    private static void AssertUnavailable(Rig rig)
    {
        AssertResetRequired(() => _ = rig.Environment.CurrentState);
        AssertResetRequired(() => _ = rig.Environment.CurrentFrame);
        AssertResetRequired(() => _ = rig.Environment.IsWin);
        AssertResetRequired(() => rig.Environment.GetVectorObservation());
        AssertResetRequired(() => rig.Environment.GetVisualObservation());
        var count = rig.Events.Count;
        AssertResetRequired(() => rig.Environment.Step(0));
        Assert.Equal(count, rig.Events.Count);
    }

    private static void AssertResetRequired(Action action) =>
        Assert.Contains(
            "reset", Assert.Throws<InvalidOperationException>(action).Message, StringComparison.OrdinalIgnoreCase);

    private static Frame Pixel(byte value) => new([value, 0, value, 255], 1, 1, 4);
    private sealed record State(int Value, int Cursor) : LiveGameState;

    private sealed class Rig : IWindowLocator, IScreenCapture, IInputSender, ILiveTiming, IGameReader
    {
        private TimeSpan _elapsed;
        private int _windowNumber;
        public List<string> Events { get; } = [];
        public List<Frame> Captured { get; } = [];
        public List<(LiveGameState? Previous, int? Action)> Reads { get; } = [];
        public Queue<Frame> Frames { get; } = [];
        public Queue<Exception> ReadFailures { get; } = [];
        public string? FailureStage { get; set; }
        public Exception? PersistentReadFailure { get; set; }
        public Exception? CaptureFailure { get; set; }
        public Exception? RetryDelayFailure { get; set; }
        public int CaptureCostMs { get; set; }
        public int ReadCostMs { get; set; }
        public int ElapsedReads { get; private set; }
        public int Board { get; private set; }
        public int EncoderCalls { get; private set; }
        public int RegionCalls { get; private set; }
        public int TerminalAt { get; set; } = int.MaxValue;
        public bool Win { get; set; }
        public LiveBackend Backend { get; }
        public LiveGameProfile Profile { get; }
        public LiveWindowEnvironment Environment { get; }

        public Rig(int vectorSize = 2, int maxSteps = 10, int timeoutMs = 125)
        {
            Backend = new(this, this, this);
            Profile = new("Fake game", new EnvironmentSpec(vectorSize, 3, 1, 1, 6,
                    ["Up", "Down", "Left", "Right", "Open", "Flag"]),
                [[new(Key.W, SettleAfter: TimeSpan.FromMilliseconds(5))], [new(Key.S)],
                    [new(Key.A)], [new(Key.D)], [new(Key.O)],
                    [new(Key.P, Key.Control, TimeSpan.FromMilliseconds(5))]],
                [new(Key.O, Key.Control, TimeSpan.FromMilliseconds(10)), new(Key.P)],
                TimeSpan.FromMilliseconds(15), TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(timeoutMs), maxSteps, this);
            Environment = new(Profile, Backend, this);
        }

        public TimeSpan Elapsed
        {
            get
            {
                ElapsedReads++;
                return _elapsed;
            }
        }
        private void Fail(string stage)
        {
            if (FailureStage == stage)
                throw new InvalidOperationException(stage == "find" ? "Window 'Fake game' missing" : $"{stage} failed");
        }
        public GameWindow Find(string titleContains)
        {
            Events.Add($"find:{titleContains}");
            Fail("find");
            return new(++_windowNumber, new(0, 0, 1, 1));
        }
        public void Focus(GameWindow window)
        {
            Events.Add($"focus:{window.Handle}");
            Fail("focus");
        }
        public void Tap(Key key)
        {
            Events.Add($"tap:{key}");
            Fail("tap");
            if (key == Key.W) Board += 7;
        }
        public void Chord(Key modifier, Key key)
        {
            Events.Add($"chord:{modifier}:{key}");
            Fail("tap");
            if (key == Key.O) Board = 0;
            if (key == Key.P) Board += 7;
        }
        public void Delay(TimeSpan duration)
        {
            Events.Add($"delay:{duration.TotalMilliseconds}");
            Fail("delay");
            if (duration == TimeSpan.FromMilliseconds(50) && RetryDelayFailure is not null)
                throw RetryDelayFailure;
            _elapsed += duration;
        }
        public Frame Capture(GameWindow window)
        {
            Events.Add($"capture:{_elapsed.TotalMilliseconds}");
            Fail("capture");
            if (CaptureFailure is not null) throw CaptureFailure;
            _elapsed += TimeSpan.FromMilliseconds(CaptureCostMs);
            var frame = Frames.Count > 0 ? Frames.Dequeue() : Pixel((byte)Board);
            Captured.Add(frame);
            return frame;
        }
        public LiveGameState Read(Frame frame, LiveGameState? previous, int? actionIndex)
        {
            Events.Add("read");
            Reads.Add((previous, actionIndex));
            _elapsed += TimeSpan.FromMilliseconds(ReadCostMs);
            Fail("read");
            if (ReadFailures.Count > 0) throw ReadFailures.Dequeue();
            if (PersistentReadFailure is not null) throw PersistentReadFailure;
            return new State(frame.Bgra[0], previous is State state ? state.Cursor + 1 : 0);
        }
        public float GetReward(LiveGameState previous, LiveGameState current)
        {
            Fail("reward");
            return ((State)current).Value - ((State)previous).Value;
        }
        public bool IsTerminated(LiveGameState state)
        {
            Fail("terminal");
            return ((State)state).Value >= TerminalAt;
        }
        public bool IsWin(LiveGameState state)
        {
            Fail("win");
            return Win && ((State)state).Value >= TerminalAt;
        }
        public float[] EncodeVector(LiveGameState state)
        {
            EncoderCalls++;
            return [((State)state).Value, ((State)state).Cursor];
        }
        public PixelRect? GetVisualRegion(LiveGameState state)
        {
            RegionCalls++;
            return new(0, 0, 1, 1);
        }
        public int[] GetProbeState(LiveGameState state) => [((State)state).Value];
        public bool IsCleanReset(LiveGameState state) => ((State)state).Value == 0;
    }
}
