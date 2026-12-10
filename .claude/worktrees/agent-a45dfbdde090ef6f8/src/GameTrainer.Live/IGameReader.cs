namespace GameTrainer.Live;

public interface IGameReader
{
    LiveGameState Read(Frame frame, LiveGameState? previous, int? actionIndex);
    float GetReward(LiveGameState previous, LiveGameState current);
    bool IsTerminated(LiveGameState state);
    bool IsWin(LiveGameState state);
    float[] EncodeVector(LiveGameState state);
    PixelRect? GetVisualRegion(LiveGameState state);
    int[] GetProbeState(LiveGameState state);
    bool IsCleanReset(LiveGameState state);
}
