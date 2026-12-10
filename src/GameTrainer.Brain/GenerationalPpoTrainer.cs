using GameTrainer.Core;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;
using TorchSharp;
using static TorchSharp.torch;

namespace GameTrainer.Brain;

/// <summary>
/// Hyperparameters for <see cref="GenerationalPpoTrainer"/>.
/// </summary>
/// <param name="TotalEpisodes">Total training episodes to run.</param>
/// <param name="BatchEpisodes">Number of episodes collected per PPO update.</param>
/// <param name="UpdateEpochs">Number of optimization passes per PPO batch.</param>
/// <param name="LearningRate">Adam optimizer learning rate.</param>
/// <param name="Gamma">Discount factor for future rewards.</param>
/// <param name="ClipEpsilon">PPO ratio clipping range.</param>
/// <param name="ValueLossCoeff">Weight on critic mean-squared-error loss.</param>
/// <param name="EntropyCoeff">Weight on policy entropy bonus.</param>
/// <param name="InitialDistillationWeight">Starting weight on parent distillation loss.</param>
/// <param name="DistillationWarmupEpisodes">Episodes over which distillation weight decays to zero.</param>
/// <param name="GaeLambda">Generalized Advantage Estimation lambda in (0, 1];
/// 1.0 preserves v1.0 Monte-Carlo returns.</param>
/// <param name="MinibatchSize">Minibatch size per PPO update step; 0 uses full-batch updates (v1.0 default).</param>
/// <param name="MaxGradNorm">Maximum L2 norm for gradient clipping; 0 disables clipping (v1.0 default).</param>
/// <param name="FinalEvaluationEpisodes">Number of post-training evaluation episodes;
/// 0 skips redundant evaluation.</param>
public sealed record TrainingConfig(
    int TotalEpisodes = 200,
    int BatchEpisodes = 10,
    int UpdateEpochs = 4,
    float LearningRate = 3e-3f,
    float Gamma = 0.99f,
    float ClipEpsilon = 0.2f,
    float ValueLossCoeff = 0.5f,
    float EntropyCoeff = 0.01f,
    float InitialDistillationWeight = 1.0f,
    int DistillationWarmupEpisodes = 120,
    float GaeLambda = 1.0f,
    int MinibatchSize = 0,
    float MaxGradNorm = 0f,
    int FinalEvaluationEpisodes = 50);

/// <summary>
/// Summary result returned when a generational training run completes.
/// </summary>
public sealed record TrainingSummary(
    float FinalMeanReward,
    float FinalGoalRate,
    int TotalEpisodes,
    IReadOnlyList<EpisodeMetricPoint> Metrics);

/// <summary>
/// Generational PPO trainer supporting:
/// - <see cref="GenerationalMode.Scratch"/>: pure trial-and-error RL
/// - <see cref="GenerationalMode.Coach"/>: side-by-side action probability distillation with decaying Lambda(t)
/// - <see cref="GenerationalMode.CoachAndCopyHead"/>: direct <see cref="DecisionHead"/> weight transplant + coaching
/// </summary>
public sealed class GenerationalPpoTrainer
{
    /// <summary>Episodes used for the final summary evaluation and the default <see cref="Evaluate"/> run.</summary>
    public const int FinalEvaluationEpisodes = 50;

    private sealed record StepTransition(
        float[] ObservationFlat,
        int ActionIndex,
        float OldLogProb,
        float Value,
        float Reward,
        bool Terminated,
        bool Done,
        float[]? ParentProbs);

    private sealed record EpisodeTrajectory(
        List<StepTransition> Steps,
        float BootstrapValue);

    /// <summary>
    /// Trains with finite-value guards and enriches propagated failures with one-based
    /// training episode/step, batch bounds, and update epoch without replacing their code.
    /// </summary>
    public TrainingSummary Train(
        IGameEnvironment env,
        ModularPolicy student,
        ModularPolicy? parent = null,
        GenerationalMode mode = GenerationalMode.Scratch,
        TrainingConfig? config = null,
        Action<EpisodeMetricPoint>? onMetric = null,
        Action<string>? onLog = null,
        Random? rng = null)
    {
        ArgumentNullException.ThrowIfNull(env);
        ArgumentNullException.ThrowIfNull(student);

        if (mode is GenerationalMode.Coach or GenerationalMode.CoachAndCopyHead && parent is null)
        {
            throw new ArgumentNullException(
                nameof(parent),
                $"A frozen parent policy is required when training in {mode} mode.");
        }

        ValidateConfig(config ??= new TrainingConfig());
        rng ??= new Random();

        if (mode == GenerationalMode.CoachAndCopyHead && parent is not null)
        {
            student.CopyDecisionHeadFrom(parent);
            onLog?.Invoke(
                $"Transplanted DecisionHead weights (LatentDim={parent.LatentDim}, " +
                $"Actions={parent.Spec.ActionCount}) from parent ({parent.Modality}) " +
                $"to student ({student.Modality}).");
        }

        parent?.eval();
        student.train();

        using var optimizer = optim.Adam(student.parameters(), lr: config.LearningRate);
        var metrics = new List<EpisodeMetricPoint>();
        var batchBuffer = new List<EpisodeTrajectory>();
        var batchRewards = new List<float>();
        var batchGoals = new List<int>();

        onLog?.Invoke(
            $"Starting training: Modality={student.Modality}, Mode={mode}, Episodes={config.TotalEpisodes}");

        for (var episode = 1; episode <= config.TotalEpisodes; episode++)
        {
            var stage = "rollout";
            var step = 0;
            var batchStartEpisode = episode - batchBuffer.Count;
            try
            {
                var rollout = CollectEpisode(env, student, parent, mode, config, rng, () => ++step);
                batchBuffer.Add(rollout.Trajectory);
                batchRewards.Add(rollout.Reward);
                batchGoals.Add(rollout.ReachedGoal ? 1 : 0);

                var isBatchBoundary = batchBuffer.Count >= config.BatchEpisodes || episode == config.TotalEpisodes;
                if (!isBatchBoundary)
                {
                    continue;
                }

                stage = "update";
                var lambda = ComputeDistillationWeight(mode, batchStartEpisode, config);

                UpdatePolicy(student, optimizer, batchBuffer, config, lambda, rng);

                var meanReward = batchRewards.Average();
                var goalRate = (float)batchGoals.Average();
                var metric = new EpisodeMetricPoint(
                    Episode: episode,
                    MeanReward: meanReward,
                    GoalRate: goalRate,
                    DistillationWeight: lambda,
                    Timestamp: DateTimeOffset.UtcNow);

                metrics.Add(metric);
                onMetric?.Invoke(metric);
                onLog?.Invoke(
                    $"Episode {episode,4}/{config.TotalEpisodes}: MeanReward={meanReward:+0.00;-0.00}, " +
                    $"GoalRate={goalRate * 100f:0.0}%, Lambda={lambda:0.00}");

                batchBuffer.Clear();
                batchRewards.Clear();
                batchGoals.Clear();
            }
            catch (Exception exception) when (ErrorDiagnostic.AnnotateOperational(exception, null,
                ("trainingStage", stage), ("trainingEpisode", episode), ("trainingStep", step),
                ("trainingBatchStartEpisode", batchStartEpisode), ("trainingBatchEndEpisode", episode)))
            {
                throw;
            }
        }

        // Compute final evaluation over configured episodes (0 skips when caller evaluates separately)
        var (finalMeanReward, finalGoalRate) = config.FinalEvaluationEpisodes > 0
            ? Evaluate(env, student, episodes: config.FinalEvaluationEpisodes, rng)
            : metrics.Count > 0
                ? (metrics[^1].MeanReward, metrics[^1].GoalRate)
                : (0f, 0f);
        onLog?.Invoke(
            $"Finished training: FinalEval MeanReward={finalMeanReward:+0.00;-0.00}, " +
            $"GoalRate={finalGoalRate * 100f:0.0}%");

        return new TrainingSummary(
            FinalMeanReward: finalMeanReward,
            FinalGoalRate: finalGoalRate,
            TotalEpisodes: config.TotalEpisodes,
            Metrics: metrics);
    }

    private sealed record Rollout(EpisodeTrajectory Trajectory, float Reward, bool ReachedGoal);

    // nextStep advances the caller's one-based step counter so failures report the failing step.
    private static Rollout CollectEpisode(
        IGameEnvironment env,
        ModularPolicy student,
        ModularPolicy? parent,
        GenerationalMode mode,
        TrainingConfig config,
        Random rng,
        Func<int> nextStep)
    {
        env.Reset();
        var trajectory = new List<StepTransition>();
        var episodeReward = 0f;
        var reachedGoal = false;

        while (true)
        {
            nextStep();
            var obsFlat = student.Modality == TrainingModality.Vector
                ? env.GetVectorObservation()
                : env.GetVisualObservation().Pixels;
            FiniteValues.Require(obsFlat, "observation");

            var parentProbs = parent is not null && mode != GenerationalMode.Scratch
                ? GetParentProbabilities(parent, env)
                : null;

            var (actionIndex, logProb, value, _) = student.SampleAction(env, rng);
            var outcome = env.Step(actionIndex);
            FiniteValues.Require(outcome.Reward, "reward");

            trajectory.Add(new StepTransition(
                obsFlat, actionIndex, logProb, value, outcome.Reward, outcome.Terminated, outcome.Done, parentProbs));

            episodeReward += outcome.Reward;
            FiniteValues.Require(episodeReward, "episodeReward");
            reachedGoal |= outcome.IsGoal;

            if (outcome.Done)
            {
                var bootstrapValue = 0f;
                if (config.GaeLambda < 1.0f && outcome.Truncated && !outcome.Terminated)
                {
                    using var scope = NewDisposeScope();
                    using var _ = no_grad();
                    using var nextObs = student.CreateObservationTensor(env);
                    var (_, nextValueTensor) = student.ForwardTensor(nextObs);
                    bootstrapValue = nextValueTensor.ToSingle();
                    FiniteValues.Require(bootstrapValue, "stateValue");
                }

                return new Rollout(new EpisodeTrajectory(trajectory, bootstrapValue), episodeReward, reachedGoal);
            }
        }
    }

    private static float[] GetParentProbabilities(ModularPolicy parent, IGameEnvironment env)
    {
        try
        {
            return parent.GetActionProbabilities(env);
        }
        catch (Exception exception) when (
            ErrorDiagnostic.AnnotateOperational(exception, null, ("policyRole", "parent")))
        {
            throw;
        }
    }

    /// <summary>Evaluates with the same inference/reward guards and one-based evaluation context.</summary>
    public static (float MeanReward, float GoalRate) Evaluate(
        IGameEnvironment env,
        ModularPolicy policy,
        int episodes = FinalEvaluationEpisodes,
        Random? rng = null)
    {
        rng ??= new Random();
        policy.eval();

        var totalReward = 0f;
        var goals = 0;

        for (var ep = 0; ep < episodes; ep++)
        {
            var step = 0;
            try
            {
                env.Reset();
                var reachedGoal = false;
                while (true)
                {
                    step++;
                    var probs = policy.GetActionProbabilities(env);
                    // Greedy/stochastic evaluation with slight exploration if tied
                    var action = SelectEvaluationAction(probs, rng);
                    var outcome = env.Step(action);
                    FiniteValues.Require(outcome.Reward, "reward");
                    totalReward += outcome.Reward;
                    FiniteValues.Require(totalReward, "evaluationReward");
                    if (outcome.IsGoal) reachedGoal = true;
                    if (outcome.Done) break;
                }

                if (reachedGoal) goals++;
            }
            catch (Exception exception) when (ErrorDiagnostic.AnnotateOperational(exception, null,
                ("trainingStage", "evaluation"), ("trainingEpisode", ep + 1), ("trainingStep", step)))
            {
                throw;
            }
        }

        return (totalReward / episodes, (float)goals / episodes);
    }

    public static float ComputeDistillationWeight(
        GenerationalMode mode,
        int currentEpisode,
        TrainingConfig config)
    {
        if (mode == GenerationalMode.Scratch)
        {
            return 0f;
        }

        var warmup = Math.Max(1, config.DistillationWarmupEpisodes);
        var progress = (float)(currentEpisode - 1) / warmup;
        return config.InitialDistillationWeight * Math.Max(0f, 1f - progress);
    }

    private static void UpdatePolicy(
        ModularPolicy student,
        optim.Optimizer optimizer,
        List<EpisodeTrajectory> trajectories,
        TrainingConfig config,
        float distillationWeight,
        Random rng)
    {
        var allSteps = new List<StepTransition>();
        var allReturns = new List<float>();
        var allAdvantages = new List<float>();

        foreach (var episodeTraj in trajectories)
        {
            var traj = episodeTraj.Steps;
            if (traj.Count == 0)
            {
                continue;
            }

            if (config.GaeLambda < 1.0f)
            {
                var advantages = new float[traj.Count];
                var returns = new float[traj.Count];
                var gae = 0f;
                for (var t = traj.Count - 1; t >= 0; t--)
                {
                    var nextValue = t == traj.Count - 1
                        ? (traj[t].Terminated ? 0f : episodeTraj.BootstrapValue)
                        : traj[t + 1].Value;
                    var delta = traj[t].Reward + config.Gamma * nextValue - traj[t].Value;
                    gae = delta + config.Gamma * config.GaeLambda * gae;
                    advantages[t] = gae;
                    returns[t] = gae + traj[t].Value;
                }

                for (var t = 0; t < traj.Count; t++)
                {
                    allSteps.Add(traj[t]);
                    allReturns.Add(returns[t]);
                    allAdvantages.Add(advantages[t]);
                }
            }
            else
            {
                var runningReturn = 0f;
                var returns = new float[traj.Count];
                for (var t = traj.Count - 1; t >= 0; t--)
                {
                    runningReturn = traj[t].Reward + config.Gamma * runningReturn;
                    returns[t] = runningReturn;
                }

                for (var t = 0; t < traj.Count; t++)
                {
                    allSteps.Add(traj[t]);
                    allReturns.Add(returns[t]);
                    allAdvantages.Add(returns[t] - traj[t].Value);
                }
            }
        }

        if (allSteps.Count == 0)
        {
            return;
        }

        // Normalize advantages for stable PPO updates
        var advMean = allAdvantages.Average();
        var advVar = allAdvantages.Select(a => (a - advMean) * (a - advMean)).Average();
        var advStd = MathF.Sqrt(advVar + 1e-8f);
        var normalizedAdv = allAdvantages.Select(a => (a - advMean) / advStd).ToArray();

        var count = allSteps.Count;
        var obsStride = allSteps[0].ObservationFlat.Length;
        var flatObs = new float[count * obsStride];
        var actions = new long[count];
        var oldLogProbs = new float[count];
        var returnsArray = allReturns.ToArray();
        var hasParent = distillationWeight > 0f && allSteps[0].ParentProbs is not null;
        var actionCount = student.Spec.ActionCount;
        var flatParentProbs = hasParent ? new float[count * actionCount] : null;

        for (var i = 0; i < count; i++)
        {
            Array.Copy(allSteps[i].ObservationFlat, 0, flatObs, i * obsStride, obsStride);
            actions[i] = allSteps[i].ActionIndex;
            oldLogProbs[i] = allSteps[i].OldLogProb;

            if (hasParent && allSteps[i].ParentProbs is { } pProbs)
            {
                Array.Copy(pProbs, 0, flatParentProbs!, i * actionCount, actionCount);
            }
        }

        var useMinibatches = config.MinibatchSize > 0;
        var batchSize = useMinibatches ? Math.Min(config.MinibatchSize, count) : count;
        var indices = useMinibatches ? Enumerable.Range(0, count).ToArray() : null;

        for (var epoch = 0; epoch < config.UpdateEpochs; epoch++)
        {
            try
            {
                if (indices is not null)
                {
                    for (var i = indices.Length - 1; i > 0; i--)
                    {
                        var j = rng.Next(i + 1);
                        (indices[i], indices[j]) = (indices[j], indices[i]);
                    }
                }

                for (var start = 0; start < count; start += batchSize)
                {
                    var mbCount = Math.Min(batchSize, count - start);
                    float[] mbFlatObs;
                    long[] mbActions;
                    float[] mbOldLogProbs;
                    float[] mbReturns;
                    float[] mbAdv;
                    float[]? mbFlatParentProbs;

                    if (indices is null)
                    {
                        mbFlatObs = flatObs;
                        mbActions = actions;
                        mbOldLogProbs = oldLogProbs;
                        mbReturns = returnsArray;
                        mbAdv = normalizedAdv;
                        mbFlatParentProbs = flatParentProbs;
                    }
                    else
                    {
                        mbFlatObs = new float[mbCount * obsStride];
                        mbActions = new long[mbCount];
                        mbOldLogProbs = new float[mbCount];
                        mbReturns = new float[mbCount];
                        mbAdv = new float[mbCount];
                        mbFlatParentProbs = hasParent ? new float[mbCount * actionCount] : null;

                        for (var k = 0; k < mbCount; k++)
                        {
                            var idx = indices[start + k];
                            Array.Copy(flatObs, idx * obsStride, mbFlatObs, k * obsStride, obsStride);
                            mbActions[k] = actions[idx];
                            mbOldLogProbs[k] = oldLogProbs[idx];
                            mbReturns[k] = returnsArray[idx];
                            mbAdv[k] = normalizedAdv[idx];
                            if (mbFlatParentProbs is not null && flatParentProbs is not null)
                            {
                                Array.Copy(
                                    flatParentProbs, idx * actionCount,
                                    mbFlatParentProbs, k * actionCount, actionCount);
                            }
                        }
                    }

                    long[] obsShape = student.Modality == TrainingModality.Vector
                        ? [mbCount, student.Spec.VectorObservationSize]
                        : [mbCount, student.Spec.VisualChannels, student.Spec.VisualHeight, student.Spec.VisualWidth];

                    using var scope = NewDisposeScope();

                    using var obsTensor = tensor(mbFlatObs, obsShape, dtype: ScalarType.Float32);
                    using var actionsTensor = tensor(mbActions, [mbCount, 1], dtype: ScalarType.Int64);
                    using var oldLogProbsTensor = tensor(mbOldLogProbs, [mbCount], dtype: ScalarType.Float32);
                    using var returnsTensor = tensor(mbReturns, [mbCount], dtype: ScalarType.Float32);
                    using var advTensor = tensor(mbAdv, [mbCount], dtype: ScalarType.Float32);

                    var (logits, values) = student.ForwardTensor(obsTensor);
                    using var logProbs = nn.functional.log_softmax(logits, dim: -1);
                    using var probs = nn.functional.softmax(logits, dim: -1);
                    FiniteValues.Require(probs, "probabilities");
                    FiniteValues.Require(values, "stateValue");

                    using var selectedLogProbs = logProbs.gather(dim: 1, index: actionsTensor).squeeze(1);
                    using var ratio = exp(selectedLogProbs - oldLogProbsTensor);
                    using var surr1 = ratio * advTensor;
                    using var surr2 = clamp(ratio, 1.0f - config.ClipEpsilon, 1.0f + config.ClipEpsilon) * advTensor;
                    using var policyLoss = -minimum(surr1, surr2).mean();

                    using var valuePred = values.squeeze(1);
                    using var valueLoss = nn.functional.mse_loss(valuePred, returnsTensor);
                    using var entropy = -(probs * logProbs).sum(dim: -1).mean();

                    using var baseLoss = policyLoss
                        + config.ValueLossCoeff * valueLoss
                        - config.EntropyCoeff * entropy;

                    Tensor totalLoss;
                    if (hasParent && mbFlatParentProbs is not null)
                    {
                        using var parentProbsTensor = tensor(
                            mbFlatParentProbs, [mbCount, actionCount], dtype: ScalarType.Float32);
                        using var distillLoss = -(parentProbsTensor * logProbs).sum(dim: -1).mean();
                        totalLoss = baseLoss + distillationWeight * distillLoss;
                    }
                    else
                    {
                        totalLoss = baseLoss.alias();
                    }

                    using (totalLoss)
                    {
                        FiniteValues.Require(totalLoss.ToSingle(), "totalLoss");
                        optimizer.zero_grad();
                        totalLoss.backward();
                        if (config.MaxGradNorm > 0f)
                        {
                            nn.utils.clip_grad_norm_(student.parameters(), config.MaxGradNorm);
                        }
                        optimizer.step();
                    }
                }
            }
            catch (Exception exception) when (
                ErrorDiagnostic.AnnotateOperational(exception, null, ("trainingUpdateEpoch", epoch + 1)))
            {
                throw;
            }
        }
    }

    private static int SelectEvaluationAction(float[] probs, Random rng)
    {
        var sample = (float)rng.NextDouble();
        var cumulative = 0f;
        for (var i = 0; i < probs.Length - 1; i++)
        {
            cumulative += probs[i];
            if (sample <= cumulative)
            {
                return i;
            }
        }
        return probs.Length - 1;
    }

    private static void ValidateConfig(TrainingConfig config)
    {
        if (config.TotalEpisodes <= 0)
            throw new ArgumentOutOfRangeException(nameof(config), "TotalEpisodes must be positive.");
        if (config.BatchEpisodes <= 0)
            throw new ArgumentOutOfRangeException(nameof(config), "BatchEpisodes must be positive.");
        if (!float.IsFinite(config.GaeLambda) || config.GaeLambda <= 0f || config.GaeLambda > 1f)
            throw new ArgumentOutOfRangeException(nameof(config), "GaeLambda must be in (0, 1].");
        if (config.MinibatchSize < 0)
            throw new ArgumentOutOfRangeException(nameof(config), "MinibatchSize must be non-negative.");
        if (!float.IsFinite(config.MaxGradNorm) || config.MaxGradNorm < 0f)
            throw new ArgumentOutOfRangeException(nameof(config), "MaxGradNorm must be non-negative.");
    }
}
