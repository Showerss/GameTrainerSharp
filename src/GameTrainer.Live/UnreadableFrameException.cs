namespace GameTrainer.Live;

public class UnreadableFrameException(string message, Exception? innerException = null)
    : Exception(message, innerException);
