using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Live;
using static GameTrainer.Tests.LiveWindowEnvironmentTestKit;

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
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(rig.Profile, rig.Backend with { Input = null! }, rig));
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(rig.Profile, rig.Backend with { Capture = null! }, rig));
        Assert.Throws<ArgumentNullException>(() => new LiveWindowEnvironment(rig.Profile, rig.Backend with { WindowLocator = null! }, rig));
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
        Assert.DoesNotContain(rig.Events, e => e.StartsWith("tap:") || e.StartsWith("chord:") || e.StartsWith("capture:"));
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
}
