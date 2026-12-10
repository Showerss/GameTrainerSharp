using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;

namespace GameTrainer.Tests.GameBoy;

public sealed class GameBoyEnvironmentTests
{
    private static readonly byte[] SampleRom = [0x00, 0xC3, 0x50, 0x01];

    private static GameBoyGameProfile CreateProfile(
        int frameSkip = 4,
        int actionHoldFrames = 2,
        int maxJitterFrames = 3,
        int maxSteps = 50,
        int starvationLimit = 10,
        float appleReward = 1.0f,
        float deathPenalty = -1.0f,
        float stepPenalty = -0.005f,
        IReadOnlyList<BootStep>? bootSequence = null,
        Func<ReadOnlySpan<byte>, GameBoyRamState>? readState = null,
        IReadOnlyList<BootStep>? gameplayStartSequence = null,
        IReadOnlyList<BootStep>? layoutAdvanceSequence = null) =>
        new(
            Id: "gb-test",
            DisplayName: "GB Test",
            Description: "Synthetic test profile",
            ActionButtons:
            [
                GameBoyButtons.Up,
                GameBoyButtons.Down,
                GameBoyButtons.Left,
                GameBoyButtons.Right
            ],
            ActionNames: ["Up", "Down", "Left", "Right"],
            FrameSkip: frameSkip,
            ActionHoldFrames: actionHoldFrames,
            MaxJitterFrames: maxJitterFrames,
            MaxSteps: maxSteps,
            StarvationLimit: starvationLimit,
            AppleReward: appleReward,
            DeathPenalty: deathPenalty,
            StepPenalty: stepPenalty,
            BootSequence: bootSequence ?? [new BootStep(GameBoyButtons.Start, 3), new BootStep(GameBoyButtons.None, 2)],
            ReadState: readState ?? (wram => new GameBoyRamState(Score: wram[0], IsGameOver: wram[1] != 0)),
            GameplayStartSequence: gameplayStartSequence,
            LayoutAdvanceSequence: layoutAdvanceSequence);

    // Synthetic pre-gameplay screen: each Select frame advances a layout counter (WRAM[2]);
    // each A frame enters gameplay (WRAM[3] = 1). Both live in WRAM so save states capture them.
    private const int LayoutCounterOffset = 2;
    private const int GameplayFlagOffset = 3;

    private static FakeGameBoyCore CreateLayoutAwareCore()
    {
        var core = new FakeGameBoyCore();
        core.OnStepFrame = c =>
        {
            if (c.CurrentButtons == GameBoyButtons.Select && c.Wram[GameplayFlagOffset] == 0)
                c.Wram[LayoutCounterOffset]++;
            if (c.CurrentButtons == GameBoyButtons.A)
                c.Wram[GameplayFlagOffset] = 1;
        };
        return core;
    }

    private static GameBoyGameProfile CreateLayoutProfile() =>
        CreateProfile(
            maxJitterFrames: 0,
            bootSequence: [new BootStep(GameBoyButtons.None, 2)],
            gameplayStartSequence: [new BootStep(GameBoyButtons.A, 1), new BootStep(GameBoyButtons.None, 1)],
            layoutAdvanceSequence: [new BootStep(GameBoyButtons.Select, 1), new BootStep(GameBoyButtons.None, 1)]);

    [Fact]
    public void Observations_UseProfilePixelIntensity_WhenDefined()
    {
        using var core = new FakeGameBoyCore();
        core.FillFramebuffer(255, 255, 255);
        var profile = CreateProfile(maxJitterFrames: 0, bootSequence: []) with { PixelIntensity = (_, _, _) => 0.25f };
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1));

        env.Reset();
        Assert.All(env.GetVisualObservation().Pixels, v => Assert.Equal(0.25f, v, precision: 5));
        env.Step(0);
        Assert.All(env.GetVisualObservation().Pixels, v => Assert.Equal(0.25f, v, precision: 5));
    }

    [Fact]
    public void Reset_WithStartLayoutRange_DrawsGameplayStartsOnlyFromThatRange()
    {
        using var core = CreateLayoutAwareCore();
        using var env = new GameBoyEnvironment(
            core,
            CreateLayoutProfile(),
            SampleRom,
            rng: new Random(7),
            layouts: new StartLayoutRange(First: 2, Count: 3));

        var seen = new HashSet<int>();
        for (var episode = 0; episode < 40; episode++)
        {
            env.Reset();
            Assert.Equal(1, core.Wram[GameplayFlagOffset]);
            Assert.Equal(env.CurrentStartLayout, core.Wram[LayoutCounterOffset]);
            seen.Add(env.CurrentStartLayout);
        }

        Assert.Equal([2, 3, 4], seen.Order());
        // Layouts are built once: four advances (to reach layout 4) and three gameplay starts in total.
        Assert.Equal(4, core.ButtonHistory.Count(b => b == GameBoyButtons.Select));
        Assert.Equal(3, core.ButtonHistory.Count(b => b == GameBoyButtons.A));
    }

    [Fact]
    public void Reset_WithDefaultSingleLayout_RunsGameplayStartOnceAndNeverAdvancesLayouts()
    {
        using var core = CreateLayoutAwareCore();
        using var env = new GameBoyEnvironment(core, CreateLayoutProfile(), SampleRom, rng: new Random(7));

        env.Reset();
        env.Step(0);
        env.Reset();

        Assert.Equal(0, env.CurrentStartLayout);
        Assert.Equal(0, core.Wram[LayoutCounterOffset]);
        Assert.Equal(1, core.Wram[GameplayFlagOffset]);
        Assert.Equal(0, core.ButtonHistory.Count(b => b == GameBoyButtons.Select));
        Assert.Equal(1, core.ButtonHistory.Count(b => b == GameBoyButtons.A));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 1)]
    public void Constructor_RejectsMultipleLayouts_WhenProfileCannotAdvanceLayouts(int first, int count)
    {
        using var core = new FakeGameBoyCore();
        var profile = CreateProfile();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GameBoyEnvironment(core, profile, SampleRom, layouts: new StartLayoutRange(first, count)));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    public void Constructor_RejectsInvalidLayoutRange(int first, int count)
    {
        using var core = new FakeGameBoyCore();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GameBoyEnvironment(
                core, CreateLayoutProfile(), SampleRom, layouts: new StartLayoutRange(first, count)));
    }

    [Fact]
    public void Reset_CapturesStartSaveStateOnce_AndRestoresWithJitterOnSubsequentResets()
    {
        using var core = new FakeGameBoyCore();
        var profile = CreateProfile(maxJitterFrames: 5);
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(42));

        env.Reset();

        Assert.Equal(SampleRom, core.LoadedRom);
        var bootFrameCount = 5;
        Assert.InRange(core.FrameCount, bootFrameCount, bootFrameCount + profile.MaxJitterFrames);
        Assert.Equal(3, core.ButtonHistory.Count(b => b == GameBoyButtons.Start));

        // Mutate state and step forward
        core.Wram[0] = 7;
        env.Step(0);
        Assert.True(core.FrameCount > bootFrameCount + profile.MaxJitterFrames);

        // Subsequent reset restores save state without re-running boot sequence, then applies jitter
        env.Reset();

        Assert.Equal(0, core.Wram[0]);
        Assert.Equal(0, env.LastScore);
        Assert.InRange(core.FrameCount, bootFrameCount, bootFrameCount + profile.MaxJitterFrames);
        // Still only the original 3 Start button frames from the first boot
        Assert.Equal(3, core.ButtonHistory.Count(b => b == GameBoyButtons.Start));
    }

    [Fact]
    public void Step_ComputesScoreDeltaReward_DeathTermination_AndReachedGoalFalse()
    {
        using var core = new FakeGameBoyCore();
        var profile = CreateProfile(
            frameSkip: 4,
            actionHoldFrames: 2,
            maxJitterFrames: 0,
            appleReward: 1.0f,
            deathPenalty: -1.0f,
            stepPenalty: -0.01f);
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1));
        env.Reset();

        // Step 1: no score change, alive
        var step1 = env.Step(0);
        Assert.Equal(-0.01f, step1.Reward, 5);
        Assert.False(step1.Terminated);
        Assert.False(step1.Truncated);
        Assert.False(step1.Done);
        Assert.Equal(false, step1.ReachedGoal);
        Assert.False(step1.IsGoal);
        Assert.Equal(1, step1.Steps);

        // Step 2: score increases 0 -> 1
        core.Wram[0] = 1;
        var step2 = env.Step(3);
        Assert.Equal(1.0f - 0.01f, step2.Reward, 5);
        Assert.False(step2.Terminated);
        Assert.False(step2.Truncated);
        Assert.False(step2.Done);
        Assert.Equal(1, env.LastScore);

        // Step 3: game over
        core.Wram[1] = 1;
        var step3 = env.Step(1);
        Assert.Equal(-1.0f - 0.01f, step3.Reward, 5);
        Assert.True(step3.Terminated);
        Assert.False(step3.Truncated);
        Assert.True(step3.Done);
        Assert.Equal(false, step3.ReachedGoal);
        Assert.False(step3.IsGoal);
        Assert.Equal(3, step3.Steps);
    }

    [Fact]
    public void Step_TruncatesOnStarvationLimit_AndMaxSteps()
    {
        using var core = new FakeGameBoyCore();
        var starvationProfile = CreateProfile(
            maxJitterFrames: 0,
            maxSteps: 100,
            starvationLimit: 3);
        using (var env = new GameBoyEnvironment(core, starvationProfile, SampleRom, rng: new Random(1)))
        {
            env.Reset();

            var s1 = env.Step(0);
            var s2 = env.Step(0);
            var s3 = env.Step(0);

            Assert.False(s1.Truncated);
            Assert.False(s2.Truncated);
            Assert.True(s3.Truncated);
            Assert.False(s3.Terminated);
            Assert.True(s3.Done);
            Assert.False(s3.IsGoal);
            Assert.Equal(false, s3.ReachedGoal);
        }

        // Also verify MaxSteps truncation when score keeps resetting starvation
        using var core2 = new FakeGameBoyCore();
        var maxStepsProfile = CreateProfile(
            maxJitterFrames: 0,
            maxSteps: 4,
            starvationLimit: 10);
        using (var env2 = new GameBoyEnvironment(core2, maxStepsProfile, SampleRom, rng: new Random(1)))
        {
            env2.Reset();

            for (var i = 1; i <= 3; i++)
            {
                core2.Wram[0] = (byte)i;
                var outcome = env2.Step(0);
                Assert.False(outcome.Truncated);
                Assert.False(outcome.Done);
            }

            core2.Wram[0] = 4;
            var finalStep = env2.Step(0);
            Assert.True(finalStep.Truncated);
            Assert.False(finalStep.Terminated);
            Assert.True(finalStep.Done);
            Assert.False(finalStep.IsGoal);
            Assert.Equal(4, finalStep.Steps);
        }
    }

    [Fact]
    public void Step_ThrowsGbMemoryReadFailed_WhenWramIsTooSmall()
    {
        // Empty WRAM fails during initial Reset state read
        using var emptyCore = new FakeGameBoyCore(wramSize: 0);
        var profile = CreateProfile(
            maxJitterFrames: 0,
            readState: wram => new GameBoyRamState(Score: wram[0], IsGameOver: wram[1] != 0));
        using var envOnReset = new GameBoyEnvironment(emptyCore, profile, SampleRom, rng: new Random(1));

        var resetEx = Assert.Throws<InvalidOperationException>(() => envOnReset.Reset());
        Assert.Equal(ErrorCodes.GbMemoryReadFailed, ErrorDiagnostic.Code(resetEx));

        // Out-of-bounds WRAM read during Step also wraps with GbMemoryReadFailed
        using var smallCore = new FakeGameBoyCore(wramSize: 2);
        var reads = 0;
        var stepFailProfile = CreateProfile(
            maxJitterFrames: 0,
            bootSequence: [],
            readState: wram =>
            {
                reads++;
                return reads == 1
                    ? new GameBoyRamState(Score: wram[0], IsGameOver: false)
                    : new GameBoyRamState(Score: wram[100], IsGameOver: false);
            });
        using var envOnStep = new GameBoyEnvironment(smallCore, stepFailProfile, SampleRom, rng: new Random(1));
        envOnStep.Reset();

        var stepEx = Assert.Throws<InvalidOperationException>(() => envOnStep.Step(0));
        Assert.Equal(ErrorCodes.GbMemoryReadFailed, ErrorDiagnostic.Code(stepEx));
    }

    [Fact]
    public void Reset_ThrowsGbSaveStateFailed_WhenCoreReturnsEmptyState()
    {
        using var core = new FakeGameBoyCore { ReturnEmptySaveState = true };
        var profile = CreateProfile(maxJitterFrames: 0);
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1));

        var ex = Assert.Throws<InvalidOperationException>(() => env.Reset());

        Assert.Equal(ErrorCodes.GbSaveStateFailed, ErrorDiagnostic.Code(ex));
    }

    [Fact]
    public void Step_HoldsActionButtonsForActionHoldFrames_ThenReleasesForRemainderOfFrameSkip()
    {
        using var core = new FakeGameBoyCore();
        var profile = CreateProfile(
            frameSkip: 5,
            actionHoldFrames: 2,
            maxJitterFrames: 0,
            bootSequence: []);
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1));
        env.Reset();
        core.ButtonHistory.Clear();

        env.Step(3); // Right

        Assert.Equal(
            [
                GameBoyButtons.Right,
                GameBoyButtons.Right,
                GameBoyButtons.None,
                GameBoyButtons.None,
                GameBoyButtons.None
            ],
            core.ButtonHistory);
    }

    [Fact]
    public void Observations_ExposeStackedVisualFrame_RawRgb24Frame_AndVectorObservation()
    {
        using var core = new FakeGameBoyCore();
        core.FillFramebuffer(255, 255, 255);
        var profile = CreateProfile(maxJitterFrames: 0, bootSequence: []);
        using var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1), stackSize: 4);

        Assert.Equal(2, env.Spec.VectorObservationSize);
        Assert.Equal(4, env.Spec.VisualChannels);
        Assert.Equal(36, env.Spec.VisualHeight);
        Assert.Equal(40, env.Spec.VisualWidth);
        Assert.Equal(4, env.Spec.ActionCount);

        env.Reset();

        var visual = env.GetVisualObservation();
        Assert.Equal(4, visual.Channels);
        Assert.Equal(36, visual.Height);
        Assert.Equal(40, visual.Width);
        Assert.All(visual.Pixels, v => Assert.Equal(1.0f, v, 5));
        Assert.Equal(IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight * 3, env.LastRawRgb24Frame.Length);
        Assert.Equal(255, env.LastRawRgb24Frame[0]);

        var vec = env.GetVectorObservation();
        Assert.Equal([0f, 1f], vec);

        core.Wram[0] = 25;
        core.Wram[1] = 1;
        env.Step(0);
        Assert.Equal([0.25f, 0f], env.GetVectorObservation());

        // Custom VectorFeatures are returned directly (as a defensive copy)
        using var customCore = new FakeGameBoyCore();
        var customProfile = CreateProfile(
            maxJitterFrames: 0,
            bootSequence: [],
            readState: _ => new GameBoyRamState(Score: 3, IsGameOver: false, VectorFeatures: [0.5f, 0.75f]));
        using var customEnv = new GameBoyEnvironment(customCore, customProfile, SampleRom, rng: new Random(1));
        customEnv.Reset();
        var customVec = customEnv.GetVectorObservation();
        Assert.Equal([0.5f, 0.75f], customVec);
        customVec[0] = 99f;
        Assert.Equal([0.5f, 0.75f], customEnv.GetVectorObservation());
    }

    [Fact]
    public void Step_RejectsOutOfRangeActionIndex_AndDisposeDisposesCore()
    {
        using var core = new FakeGameBoyCore();
        var profile = CreateProfile(maxJitterFrames: 0, bootSequence: []);
        var env = new GameBoyEnvironment(core, profile, SampleRom, rng: new Random(1));
        env.Reset();

        Assert.Throws<ArgumentOutOfRangeException>(() => env.Step(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => env.Step(4));

        env.Dispose();
        Assert.True(core.IsDisposed);
    }
}
