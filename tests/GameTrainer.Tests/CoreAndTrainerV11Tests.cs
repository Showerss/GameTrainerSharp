using GameTrainer.Brain;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Games.GridWorld;

namespace GameTrainer.Tests;

public class CoreAndTrainerV11Tests
{
    [Fact]
    public void StepOutcome_DefaultsIsGoalToTerminated_AndAllowsExplicitOverride()
    {
        var gridWin = new StepOutcome(1f, Terminated: true, Truncated: false, Steps: 4);
        var snakeDeath = new StepOutcome(-1f, Terminated: true, Truncated: false, Steps: 12, ReachedGoal: false);
        var snakeGoal = new StepOutcome(1f, Terminated: false, Truncated: true, Steps: 50, ReachedGoal: true);

        Assert.True(gridWin.IsGoal);
        Assert.False(snakeDeath.IsGoal);
        Assert.True(snakeGoal.IsGoal);
    }

    [Fact]
    public void ErrorCodes_ExposesStableGameBoyDiagnostics()
    {
        Assert.Equal("GB_CORE_LOAD_FAILED", ErrorCodes.GbCoreLoadFailed);
        Assert.Equal("GB_ROM_INVALID", ErrorCodes.GbRomInvalid);
        Assert.Equal("GB_SAVE_STATE_FAILED", ErrorCodes.GbSaveStateFailed);
        Assert.Equal("GB_MEMORY_READ_FAILED", ErrorCodes.GbMemoryReadFailed);
        Assert.Equal("GB_CONCURRENT_INSTANCE", ErrorCodes.GbConcurrentInstance);
    }

    [Fact]
    public void Trainer_DoesNotCountDeathTerminationAsGoal_WhenReachedGoalIsFalse()
    {
        var env = new DeathTerminationEnvironment();
        using var student = new ModularPolicy(env.Spec, TrainingModality.Vector);
        var trainer = new GenerationalPpoTrainer();

        var summary = trainer.Train(
            env,
            student,
            config: new TrainingConfig(TotalEpisodes: 4, BatchEpisodes: 2, UpdateEpochs: 1),
            rng: new Random(42));

        Assert.Equal(0f, summary.FinalGoalRate);
        Assert.NotEmpty(summary.Metrics);
        Assert.All(summary.Metrics, m => Assert.Equal(0f, m.GoalRate));

        var (_, evalGoalRate) = GenerationalPpoTrainer.Evaluate(env, student, episodes: 4, rng: new Random(42));
        Assert.Equal(0f, evalGoalRate);
    }

    [Fact]
    public void Trainer_SupportsGaeMinibatchAndGradClipping_WithFiniteMetrics()
    {
        var descriptor = new GridWorldFixedDescriptor();
        var env = descriptor.CreateEnvironment(new Random(7));
        using var student = new ModularPolicy(descriptor.Spec, TrainingModality.Vector);
        var trainer = new GenerationalPpoTrainer();

        var summary = trainer.Train(
            env,
            student,
            config: new TrainingConfig(
                TotalEpisodes: 20,
                BatchEpisodes: 5,
                UpdateEpochs: 2,
                GaeLambda: 0.95f,
                MinibatchSize: 32,
                MaxGradNorm: 0.5f),
            rng: new Random(7));

        Assert.True(float.IsFinite(summary.FinalMeanReward));
        Assert.NotEmpty(summary.Metrics);
        Assert.All(summary.Metrics, m => Assert.True(float.IsFinite(m.MeanReward)));
    }

    [Theory]
    [InlineData(0f, 0, 0f)]
    [InlineData(-0.1f, 0, 0f)]
    [InlineData(1.1f, 0, 0f)]
    [InlineData(float.NaN, 0, 0f)]
    [InlineData(1.0f, -1, 0f)]
    [InlineData(1.0f, 0, -0.5f)]
    [InlineData(1.0f, 0, float.PositiveInfinity)]
    public void Trainer_RejectsInvalidGaeMinibatchOrGradNormConfig(
        float gaeLambda,
        int minibatchSize,
        float maxGradNorm)
    {
        var env = new DeathTerminationEnvironment();
        using var student = new ModularPolicy(env.Spec, TrainingModality.Vector);
        var trainer = new GenerationalPpoTrainer();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            trainer.Train(
                env,
                student,
                config: new TrainingConfig(
                    TotalEpisodes: 2,
                    BatchEpisodes: 1,
                    GaeLambda: gaeLambda,
                    MinibatchSize: minibatchSize,
                    MaxGradNorm: maxGradNorm)));
    }

    private sealed class DeathTerminationEnvironment : IGameEnvironment
    {
        public EnvironmentSpec Spec { get; } = new(
            VectorObservationSize: 4,
            VisualChannels: 1,
            VisualHeight: 4,
            VisualWidth: 4,
            ActionCount: 4,
            ActionNames: ["Up", "Down", "Left", "Right"]);

        public void Reset() { }

        public StepOutcome Step(int actionIndex) =>
            new(Reward: -1f, Terminated: true, Truncated: false, Steps: 1, ReachedGoal: false);

        public float[] GetVectorObservation() => [0f, 0f, 0f, 0f];

        public VisualFrame GetVisualObservation() =>
            new(Channels: 1, Height: 4, Width: 4, Pixels: new float[16]);
    }
}
