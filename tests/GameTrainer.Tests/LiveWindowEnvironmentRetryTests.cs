using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Live;
using static GameTrainer.Tests.LiveWindowEnvironmentTestKit;

namespace GameTrainer.Tests;

public class LiveWindowEnvironmentRetryTests
{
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
}
