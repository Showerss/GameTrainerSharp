namespace GameTrainer.Live;

public class BoardNotFoundException(string message, Exception? innerException = null)
    : Exception(message, innerException);
