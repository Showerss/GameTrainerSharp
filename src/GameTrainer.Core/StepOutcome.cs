namespace GameTrainer.Core;

/// <summary>
/// Outcome of one discrete <see cref="IGameEnvironment.Step"/> tick.
/// Observations (vector and/or visual) are queried via <see cref="IGameEnvironment.GetVectorObservation"/>
/// and <see cref="IGameEnvironment.GetVisualObservation"/> on the same state tick.
/// </summary>
/// <param name="Reward">Scalar reward received on this step.</param>
/// <param name="Terminated">Whether the episode reached a terminal environment state.</param>
/// <param name="Truncated">Whether the episode ended due to an external limit such as a step cap.</param>
/// <param name="Steps">Elapsed step count within the current episode.</param>
/// <param name="ReachedGoal">
/// Optional explicit goal-completion flag. When <see langword="null"/>, <see cref="IsGoal"/> defaults to
/// <see cref="Terminated"/> to preserve v1.0 GridWorld semantics.
/// </param>
public sealed record StepOutcome(
    float Reward,
    bool Terminated,
    bool Truncated,
    int Steps,
    bool? ReachedGoal = null)
{
    /// <summary>Gets whether the episode ended via termination or truncation.</summary>
    public bool Done => Terminated || Truncated;

    /// <summary>
    /// Gets whether this step counts as reaching the episode goal.
    /// Defaults to <see cref="Terminated"/> when <see cref="ReachedGoal"/> is <see langword="null"/>.
    /// </summary>
    public bool IsGoal => ReachedGoal ?? Terminated;
}
