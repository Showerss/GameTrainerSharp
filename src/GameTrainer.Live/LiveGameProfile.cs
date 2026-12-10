using GameTrainer.Core;

namespace GameTrainer.Live;

public sealed record LiveGameProfile
{
    public LiveGameProfile(
        string WindowTitleContains,
        EnvironmentSpec Spec,
        IReadOnlyList<IReadOnlyList<KeyStep>> Actions,
        IReadOnlyList<KeyStep> Reset,
        TimeSpan ActionSettle,
        TimeSpan ResetSettle,
        TimeSpan ReadTimeout,
        int MaxSteps,
        IGameReader Reader,
        LiveProbe? Probe = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(WindowTitleContains);
        ArgumentNullException.ThrowIfNull(Spec);
        ArgumentNullException.ThrowIfNull(Actions);
        ArgumentNullException.ThrowIfNull(Reset);
        ArgumentNullException.ThrowIfNull(Reader);
        if (Spec.VectorObservationSize < 0 || Spec.VisualChannels <= 0 ||
            Spec.VisualHeight <= 0 || Spec.VisualWidth <= 0)
            throw new ArgumentException(
                "Vector size must be nonnegative and visual dimensions must be positive.", nameof(Spec));
        if (Spec.ActionCount <= 0 || Spec.ActionNames is null ||
            Spec.ActionNames.Count != Spec.ActionCount || Actions.Count != Spec.ActionCount)
            throw new ArgumentException(
                "Action sequences and names must agree with the positive action count.", nameof(Actions));
        ArgumentOutOfRangeException.ThrowIfLessThan(ActionSettle, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(ResetSettle, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ReadTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxSteps);
        foreach (var action in Actions)
            ValidateSequence(action, nameof(Actions));
        ValidateSequence(Reset, nameof(Reset));

        this.WindowTitleContains = WindowTitleContains;
        this.Spec = Spec;
        this.Actions = Actions;
        this.Reset = Reset;
        this.ActionSettle = ActionSettle;
        this.ResetSettle = ResetSettle;
        this.ReadTimeout = ReadTimeout;
        this.MaxSteps = MaxSteps;
        this.Reader = Reader;
        this.Probe = Probe;
    }

    public string WindowTitleContains { get; }
    public EnvironmentSpec Spec { get; }
    public IReadOnlyList<IReadOnlyList<KeyStep>> Actions { get; }
    public IReadOnlyList<KeyStep> Reset { get; }
    public TimeSpan ActionSettle { get; }
    public TimeSpan ResetSettle { get; }
    public TimeSpan ReadTimeout { get; }
    public int MaxSteps { get; }
    public IGameReader Reader { get; }
    public LiveProbe? Probe { get; }

    private static void ValidateSequence(IReadOnlyList<KeyStep> sequence, string parameterName)
    {
        if (sequence is null || sequence.Any(step => step is null))
            throw new ArgumentException("Key sequences and steps must not be null.", parameterName);
        if (sequence.Any(step => step.SettleAfter < TimeSpan.Zero))
            throw new ArgumentOutOfRangeException(parameterName, "Key settling must not be negative.");
    }
}
