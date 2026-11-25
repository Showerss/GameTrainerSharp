namespace GameTrainer.Live;

public sealed record LiveBackend(
    IWindowLocator WindowLocator, IScreenCapture Capture, IInputSender Input);
