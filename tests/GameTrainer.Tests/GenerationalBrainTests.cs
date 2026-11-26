using GameTrainer.Brain;
using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using GameTrainer.Games.GridWorld;
using static TorchSharp.torch;

namespace GameTrainer.Tests;

public class GenerationalBrainTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Nonfinite_policy_outputs_stop_before_sampling_for_student_and_parent(bool critic, bool parent)
    {
        var env = new ScriptedEnvironment();
        using var student = new ModularPolicy(env.Spec, TrainingModality.Vector);
        using var teacher = new ModularPolicy(env.Spec, TrainingModality.Vector);
        var poisonedPolicy = parent ? teacher : student;
        using (no_grad())
        {
            foreach (var (name, parameter) in poisonedPolicy.Head.named_parameters())
                if (name.Contains(critic ? "_critic" : "_actor"))
                    parameter.fill_(float.NaN);
        }

        var error = Assert.Throws<InvalidOperationException>(() =>
            new GenerationalPpoTrainer().Train(env, student, parent: parent ? teacher : null,
                mode: parent ? GenerationalMode.Coach : GenerationalMode.Scratch,
                config: new TrainingConfig(TotalEpisodes: 1)));

        Assert.Equal(ErrorCodes.TrainNonfiniteValue, ErrorDiagnostic.Code(error));
        Assert.Equal(critic ? "stateValue" : "probabilities", error.Data["GameTrainer.Context.quantity"]);
        if (parent) Assert.Equal("parent", error.Data["GameTrainer.Context.policyRole"]);
        Assert.Equal(0, env.StepCalls);
    }

    [Fact]
    public void Nonfinite_parent_visual_observation_is_rejected_even_with_valid_student_vector()
    {
        var env = new ScriptedEnvironment { VisualObservationValue = float.NegativeInfinity };
        using var student = new ModularPolicy(env.Spec, TrainingModality.Vector);
        using var parent = new ModularPolicy(env.Spec, TrainingModality.Visual);

        var error = Assert.Throws<InvalidOperationException>(() =>
            new GenerationalPpoTrainer().Train(env, student, parent, GenerationalMode.Coach,
                new TrainingConfig(TotalEpisodes: 1)));

        Assert.Equal(ErrorCodes.TrainNonfiniteValue, ErrorDiagnostic.Code(error));
        Assert.Equal("observation", error.Data["GameTrainer.Context.quantity"]);
        Assert.Equal("parent", error.Data["GameTrainer.Context.policyRole"]);
        Assert.Equal(0, env.StepCalls);
    }

    [Fact]
    public void Nonfinite_total_loss_stops_before_optimizer_and_identifies_batch_epoch()
    {
        var env = new ScriptedEnvironment();
        using var student = new ModularPolicy(env.Spec, TrainingModality.Vector);
        env.Reset();
        using var observation = student.CreateObservationTensor(env);
        var (before, beforeValue) = student.ForwardTensor(observation);
        using (before)
        using (beforeValue)
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                new GenerationalPpoTrainer().Train(env, student,
                    config: new TrainingConfig(TotalEpisodes: 1, EntropyCoeff: float.NaN)));

            Assert.Equal(ErrorCodes.TrainNonfiniteValue, ErrorDiagnostic.Code(error));
            Assert.Equal("totalLoss", error.Data["GameTrainer.Context.quantity"]);
            Assert.Equal("update", error.Data["GameTrainer.Context.trainingStage"]);
            Assert.Equal(1, error.Data["GameTrainer.Context.trainingBatchStartEpisode"]);
            Assert.Equal(1, error.Data["GameTrainer.Context.trainingBatchEndEpisode"]);
            Assert.Equal(1, error.Data["GameTrainer.Context.trainingUpdateEpoch"]);
            var (after, afterValue) = student.ForwardTensor(observation);
            using (after)
            using (afterValue)
            {
                Assert.True(allclose(before, after));
                Assert.True(allclose(beforeValue, afterValue));
            }
        }
    }

    [Theory]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, true)]
    public void Nonfinite_observations_stop_before_actions_in_rollout_and_evaluation(float invalid, bool evaluation)
    {
        var env = new ScriptedEnvironment { ObservationValue = invalid };
        using var policy = new ModularPolicy(env.Spec, TrainingModality.Vector);

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (evaluation)
                GenerationalPpoTrainer.Evaluate(env, policy, episodes: 1);
            else
                new GenerationalPpoTrainer().Train(env, policy, config: new TrainingConfig(TotalEpisodes: 1));
        });

        Assert.Equal(ErrorCodes.TrainNonfiniteValue, ErrorDiagnostic.Code(error));
        Assert.Equal("observation", error.Data["GameTrainer.Context.quantity"]);
        Assert.Equal(0, env.StepCalls);
    }

    [Theory]
    [InlineData(float.NaN, false)]
    [InlineData(float.NegativeInfinity, true)]
    public void Nonfinite_rewards_stop_before_metrics_or_success(float invalid, bool evaluation)
    {
        var env = new ScriptedEnvironment { Reward = invalid };
        using var policy = new ModularPolicy(env.Spec, TrainingModality.Vector);
        var metrics = new List<EpisodeMetricPoint>();

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (evaluation)
                GenerationalPpoTrainer.Evaluate(env, policy, episodes: 1);
            else
                new GenerationalPpoTrainer().Train(env, policy,
                    config: new TrainingConfig(TotalEpisodes: 1), onMetric: metrics.Add);
        });

        Assert.Equal(ErrorCodes.TrainNonfiniteValue, ErrorDiagnostic.Code(error));
        Assert.Equal("reward", error.Data["GameTrainer.Context.quantity"]);
        Assert.Equal(1, error.Data["GameTrainer.Context.trainingEpisode"]);
        Assert.Equal(1, error.Data["GameTrainer.Context.trainingStep"]);
        Assert.Equal(1, env.StepCalls);
        Assert.Empty(metrics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Environment_failure_retains_identity_and_origin_with_training_context(bool evaluation)
    {
        var original = ErrorDiagnostic.Annotate(
            new InvalidOperationException("scripted capture failure"),
            ErrorCodes.LiveCaptureFailed, ("operation", "capture"));
        var env = new ScriptedEnvironment { StepError = original };
        using var policy = new ModularPolicy(env.Spec, TrainingModality.Vector);

        var error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (evaluation)
                GenerationalPpoTrainer.Evaluate(env, policy, episodes: 1);
            else
                new GenerationalPpoTrainer().Train(env, policy, config: new TrainingConfig(TotalEpisodes: 1));
        });

        Assert.Same(original, error);
        Assert.Equal(ErrorCodes.LiveCaptureFailed, ErrorDiagnostic.Code(error));
        Assert.Equal("capture", error.Data["GameTrainer.Context.operation"]);
        Assert.Equal(evaluation ? "evaluation" : "rollout", error.Data["GameTrainer.Context.trainingStage"]);
        Assert.Equal(1, error.Data["GameTrainer.Context.trainingEpisode"]);
        Assert.Equal(1, error.Data["GameTrainer.Context.trainingStep"]);
        Assert.Contains(nameof(ScriptedEnvironment.Step), error.StackTrace);
    }

    [Fact]
    public void Corrupt_checkpoint_and_blocked_save_have_distinct_artifact_codes()
    {
        var directory = Path.Combine(Directory.GetCurrentDirectory(), $"brain-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var policy = new ModularPolicy(GridWorldEnvironment.DefaultSpec, TrainingModality.Vector);
            var corruptPath = Path.Combine(directory, "corrupt.pt");
            File.WriteAllText(corruptPath, "not a checkpoint");
            var loadError = Assert.ThrowsAny<Exception>(() => policy.LoadWeights(corruptPath));
            Assert.IsType<ArgumentException>(loadError);
            Assert.Equal(ErrorCodes.ModelLoadFailed, ErrorDiagnostic.Code(loadError));
            Assert.Equal(corruptPath, loadError.Data["GameTrainer.Context.path"]);

            var savePath = Path.Combine(corruptPath, "child.pt");
            var saveError = Assert.ThrowsAny<IOException>(() => policy.SaveWeights(savePath));
            Assert.Equal(ErrorCodes.ModelSaveFailed, ErrorDiagnostic.Code(saveError));
            Assert.Equal(savePath, saveError.Data["GameTrainer.Context.path"]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(32, 4)]
    [InlineData(64, 3)]
    public void Incompatible_head_copy_is_rejected_before_mutating_weights(int latentDim, int actions)
    {
        using var parent = new DecisionHead(actions, latentDim);
        using var child = new DecisionHead(4, 64);
        using var latent = ones([1, 64], dtype: ScalarType.Float32);
        var (before, _) = child.forward(latent);
        using (before)
        {
            var error = Assert.Throws<InvalidOperationException>(() => child.CopyWeightsFrom(parent));
            Assert.Equal(ErrorCodes.ModelHeadShapeMismatch, ErrorDiagnostic.Code(error));
            Assert.Equal(latentDim, error.Data["GameTrainer.Context.sourceLatentDim"]);
            Assert.Equal(64, error.Data["GameTrainer.Context.targetLatentDim"]);
            Assert.Equal(actions, error.Data["GameTrainer.Context.sourceActionCount"]);
            Assert.Equal(4, error.Data["GameTrainer.Context.targetActionCount"]);
            var (after, _) = child.forward(latent);
            using (after) Assert.True(allclose(before, after));
        }
    }

    [Fact]
    public void Missing_checkpoint_retains_file_exception_and_identifies_load_path()
    {
        using var policy = new ModularPolicy(GridWorldEnvironment.DefaultSpec, TrainingModality.Vector);
        var path = Path.Combine(Directory.GetCurrentDirectory(), $"missing-{Guid.NewGuid():N}.pt");

        var error = Assert.Throws<FileNotFoundException>(() => policy.LoadWeights(path));

        Assert.Equal(ErrorCodes.ModelLoadFailed, ErrorDiagnostic.Code(error));
        Assert.Equal(path, error.Data["GameTrainer.Context.path"]);
    }

    [Fact]
    public void Vector_and_visual_policies_produce_matching_latent_and_head_shapes()
    {
        using var scope = NewDisposeScope();
        var spec = GridWorldEnvironment.DefaultSpec;

        using var vecPolicy = new ModularPolicy(spec, TrainingModality.Vector, latentDim: 64);
        using var visPolicy = new ModularPolicy(spec, TrainingModality.Visual, latentDim: 64);

        var env = new GridWorldEnvironment();
        env.Reset();

        using var vecObs = vecPolicy.CreateObservationTensor(env);
        using var visObs = visPolicy.CreateObservationTensor(env);

        using var vecLatent = vecPolicy.Encode(vecObs);
        using var visLatent = visPolicy.Encode(visObs);

        Assert.Equal([1L, 64L], vecLatent.shape);
        Assert.Equal([1L, 64L], visLatent.shape);

        var (vecLogits, vecValue) = vecPolicy.Head.forward(vecLatent);
        var (visLogits, visValue) = visPolicy.Head.forward(visLatent);

        Assert.Equal([1L, 4L], vecLogits.shape);
        Assert.Equal([1L, 1L], vecValue.shape);
        Assert.Equal([1L, 4L], visLogits.shape);
        Assert.Equal([1L, 1L], visValue.shape);
    }

    [Fact]
    public void CopyDecisionHeadFrom_transplants_exact_head_weights_from_vector_parent_to_visual_child()
    {
        using var scope = NewDisposeScope();
        var spec = GridWorldEnvironment.DefaultSpec;

        using var vecParent = new ModularPolicy(spec, TrainingModality.Vector, latentDim: 64);
        using var visChild = new ModularPolicy(spec, TrainingModality.Visual, latentDim: 64);

        using var testLatent = ones([2, 64], dtype: ScalarType.Float32);

        // Before transplant, random initializations differ
        visChild.CopyDecisionHeadFrom(vecParent);

        var (parentLogits, parentVal) = vecParent.Head.forward(testLatent);
        var (childLogits, childVal) = visChild.Head.forward(testLatent);

        Assert.True(allclose(parentLogits, childLogits));
        Assert.True(allclose(parentVal, childVal));
    }

    [Fact]
    public void Trainer_runs_all_three_generational_modes_and_decays_lambda()
    {
        var env = new GridWorldEnvironment(maxSteps: 25);
        var spec = env.Spec;
        var trainer = new GenerationalPpoTrainer();
        var rng = new Random(42);

        // 1. Train Vector Parent from Scratch
        using var vectorParent = new ModularPolicy(spec, TrainingModality.Vector);
        var scratchConfig = new TrainingConfig(
            TotalEpisodes: 20,
            BatchEpisodes: 10,
            UpdateEpochs: 2,
            LearningRate: 5e-3f);

        var scratchSummary = trainer.Train(
            env,
            vectorParent,
            parent: null,
            mode: GenerationalMode.Scratch,
            config: scratchConfig,
            rng: rng);

        Assert.Equal(20, scratchSummary.TotalEpisodes);
        Assert.Equal(2, scratchSummary.Metrics.Count);
        Assert.All(scratchSummary.Metrics, m => Assert.Equal(0f, m.DistillationWeight));

        // 2. Train Visual Child in Coach mode
        using var visualCoachChild = new ModularPolicy(spec, TrainingModality.Visual);
        var coachConfig = new TrainingConfig(
            TotalEpisodes: 20,
            BatchEpisodes: 10,
            UpdateEpochs: 2,
            InitialDistillationWeight: 1.0f,
            DistillationWarmupEpisodes: 20);

        var coachSummary = trainer.Train(
            env,
            visualCoachChild,
            parent: vectorParent,
            mode: GenerationalMode.Coach,
            config: coachConfig,
            rng: rng);

        Assert.Equal(2, coachSummary.Metrics.Count);
        Assert.True(coachSummary.Metrics[0].DistillationWeight > coachSummary.Metrics[1].DistillationWeight);

        // 3. Train Visual Child in CoachAndCopyHead mode
        using var visualTransplantChild = new ModularPolicy(spec, TrainingModality.Visual);
        var logs = new List<string>();
        var transplantSummary = trainer.Train(
            env,
            visualTransplantChild,
            parent: vectorParent,
            mode: GenerationalMode.CoachAndCopyHead,
            config: coachConfig,
            onLog: logs.Add,
            rng: rng);

        Assert.Equal(20, transplantSummary.TotalEpisodes);
        Assert.Contains(logs, l => l.Contains("Transplanted DecisionHead weights"));
    }

    private sealed class ScriptedEnvironment : IGameEnvironment
    {
        private readonly GridWorldEnvironment _inner = new();
        public Exception? StepError { get; init; }
        public float? ObservationValue { get; init; }
        public float? VisualObservationValue { get; init; }
        public float Reward { get; init; } = 1f;
        public int StepCalls { get; private set; }
        public EnvironmentSpec Spec => _inner.Spec;
        public void Reset() => _inner.Reset();
        public StepOutcome Step(int actionIndex)
        {
            StepCalls++;
            if (StepError is not null) throw StepError;
            return new StepOutcome(Reward, true, false, 1);
        }
        public float[] GetVectorObservation()
        {
            var observation = _inner.GetVectorObservation();
            if (ObservationValue is { } value) observation[0] = value;
            return observation;
        }
        public VisualFrame GetVisualObservation()
        {
            var observation = _inner.GetVisualObservation();
            if (VisualObservationValue is { } value) observation.Pixels[0] = value;
            return observation;
        }
    }
}
