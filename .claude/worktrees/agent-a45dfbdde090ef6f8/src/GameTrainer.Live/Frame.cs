namespace GameTrainer.Live;

public sealed record Frame
{
    public Frame(byte[] Bgra, int Width, int Height, int Stride)
    {
        ArgumentNullException.ThrowIfNull(Bgra);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Height);
        if (Stride < checked(Width * 4))
            throw new ArgumentOutOfRangeException(nameof(Stride), "Stride must contain a full BGRA row.");
        if (Bgra.Length < checked(Stride * Height))
            throw new ArgumentException("Buffer must contain all rows including stride padding.", nameof(Bgra));

        this.Bgra = (byte[])Bgra.Clone();
        this.Width = Width;
        this.Height = Height;
        this.Stride = Stride;
    }

    public byte[] Bgra { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
}
