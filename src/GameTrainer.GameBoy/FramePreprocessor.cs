using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.GameBoy;

/// <summary>
/// Pure-C# preprocessor that downsamples Game Boy 160x144 RGB24 frames to normalized
/// grayscale and maintains a fixed-depth temporal frame stack in CHW layout.
/// </summary>
public sealed class FramePreprocessor
{
    private readonly float[][] _stack;
    private readonly int _planeSize;
    private readonly Func<byte, byte, byte, float>? _pixelIntensity;

    /// <summary>Gets the number of consecutive grayscale frames stacked along the channel dimension.</summary>
    public int StackSize { get; }

    /// <summary>Gets the downsampled frame width in pixels.</summary>
    public int TargetWidth { get; }

    /// <summary>Gets the downsampled frame height in pixels.</summary>
    public int TargetHeight { get; }

    /// <summary>
    /// Initializes a new <see cref="FramePreprocessor"/> with the specified stack depth and target resolution.
    /// </summary>
    /// <param name="stackSize">Number of grayscale frames stacked as channels (default 4).</param>
    /// <param name="targetWidth">Target frame width dividing <see cref="IGameBoyCore.ScreenWidth"/>
    /// (default 40).</param>
    /// <param name="targetHeight">Target frame height dividing <see cref="IGameBoyCore.ScreenHeight"/>
    /// (default 36).</param>
    /// <param name="pixelIntensity">Optional per-pixel RGB to <c>[0, 1]</c> intensity mapping;
    /// <see langword="null"/> uses Rec.601 luminance.</param>
    public FramePreprocessor(
        int stackSize = 4,
        int targetWidth = 40,
        int targetHeight = 36,
        Func<byte, byte, byte, float>? pixelIntensity = null)
    {
        if (stackSize <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(stackSize), stackSize, "Stack size must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("stackSize", stackSize));
        }

        if (targetWidth <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "Target width must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("targetWidth", targetWidth));
        }

        if (targetHeight <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, "Target height must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("targetHeight", targetHeight));
        }

        if (IGameBoyCore.ScreenWidth % targetWidth != 0 || IGameBoyCore.ScreenHeight % targetHeight != 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentException(
                    $"Target dimensions {targetWidth}x{targetHeight} must evenly divide " +
                    $"{IGameBoyCore.ScreenWidth}x{IGameBoyCore.ScreenHeight}.",
                    nameof(targetWidth)),
                ErrorCodes.ObsShapeInvalid,
                ("targetWidth", targetWidth),
                ("targetHeight", targetHeight),
                ("srcWidth", IGameBoyCore.ScreenWidth),
                ("srcHeight", IGameBoyCore.ScreenHeight));
        }

        StackSize = stackSize;
        _pixelIntensity = pixelIntensity;
        TargetWidth = targetWidth;
        TargetHeight = targetHeight;
        _planeSize = targetWidth * targetHeight;
        _stack = new float[stackSize][];
        for (var i = 0; i < stackSize; i++)
        {
            _stack[i] = new float[_planeSize];
        }
    }

    /// <summary>
    /// Resets the frame stack by filling every channel with the downsampled grayscale representation
    /// of <paramref name="rgb24Frame"/>.
    /// </summary>
    /// <param name="rgb24Frame">Source 160x144 RGB24 framebuffer bytes.</param>
    /// <returns>A CHW <see cref="VisualFrame"/> of shape <c>(StackSize, TargetHeight, TargetWidth)</c>.</returns>
    public VisualFrame Reset(ReadOnlySpan<byte> rgb24Frame)
    {
        var gray = DownsampleRgb24ToGrayscale(
            rgb24Frame,
            IGameBoyCore.ScreenWidth,
            IGameBoyCore.ScreenHeight,
            TargetWidth,
            TargetHeight,
            _pixelIntensity);

        for (var i = 0; i < StackSize; i++)
        {
            _stack[i] = (float[])gray.Clone();
        }

        return BuildVisualFrame();
    }

    /// <summary>
    /// Shifts the oldest frame out of the stack, appends the downsampled grayscale representation of
    /// <paramref name="rgb24Frame"/> as the newest channel, and returns the updated observation.
    /// </summary>
    /// <param name="rgb24Frame">Source 160x144 RGB24 framebuffer bytes.</param>
    /// <returns>A CHW <see cref="VisualFrame"/> of shape <c>(StackSize, TargetHeight, TargetWidth)</c>.</returns>
    public VisualFrame Push(ReadOnlySpan<byte> rgb24Frame)
    {
        var gray = DownsampleRgb24ToGrayscale(
            rgb24Frame,
            IGameBoyCore.ScreenWidth,
            IGameBoyCore.ScreenHeight,
            TargetWidth,
            TargetHeight,
            _pixelIntensity);

        for (var i = 0; i < StackSize - 1; i++)
        {
            _stack[i] = _stack[i + 1];
        }

        _stack[StackSize - 1] = gray;
        return BuildVisualFrame();
    }

    /// <summary>
    /// Downsamples an RGB24 image into a normalized [0, 1] grayscale array using Rec.601 luminance
    /// (or <paramref name="pixelIntensity"/>) and box-averaging over each
    /// <c>(srcWidth / dstWidth) x (srcHeight / dstHeight)</c> block.
    /// </summary>
    /// <param name="rgb24">Packed RGB24 pixel bytes in row-major order.</param>
    /// <param name="srcWidth">Source image width in pixels.</param>
    /// <param name="srcHeight">Source image height in pixels.</param>
    /// <param name="dstWidth">Destination image width in pixels (must divide <paramref name="srcWidth"/>).</param>
    /// <param name="dstHeight">Destination image height in pixels (must divide <paramref name="srcHeight"/>).</param>
    /// <param name="pixelIntensity">Optional per-pixel RGB to <c>[0, 1]</c> intensity mapping;
    /// <see langword="null"/> uses Rec.601 luminance.</param>
    /// <returns>Row-major normalized grayscale pixels in <c>[0, 1]</c> of length <c>dstWidth * dstHeight</c>.</returns>
    public static float[] DownsampleRgb24ToGrayscale(
        ReadOnlySpan<byte> rgb24,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        Func<byte, byte, byte, float>? pixelIntensity = null)
    {
        if (srcWidth <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(srcWidth), srcWidth, "Source width must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("srcWidth", srcWidth));
        }

        if (srcHeight <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(srcHeight), srcHeight, "Source height must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("srcHeight", srcHeight));
        }

        if (dstWidth <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(dstWidth), dstWidth, "Destination width must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("dstWidth", dstWidth));
        }

        if (dstHeight <= 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(dstHeight), dstHeight, "Destination height must be positive."),
                ErrorCodes.ObsShapeInvalid,
                ("dstHeight", dstHeight));
        }

        if (srcWidth % dstWidth != 0 || srcHeight % dstHeight != 0)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentException(
                    $"Destination dimensions {dstWidth}x{dstHeight} must evenly divide " +
                    $"source dimensions {srcWidth}x{srcHeight}.",
                    nameof(dstWidth)),
                ErrorCodes.ObsShapeInvalid,
                ("srcWidth", srcWidth),
                ("srcHeight", srcHeight),
                ("dstWidth", dstWidth),
                ("dstHeight", dstHeight));
        }

        var expectedLength = (long)srcWidth * srcHeight * 3L;
        if (rgb24.Length != expectedLength)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentException(
                    $"Expected {expectedLength} RGB24 bytes for {srcWidth}x{srcHeight}, but received {rgb24.Length}.",
                    nameof(rgb24)),
                ErrorCodes.ObsShapeInvalid,
                ("expectedLength", expectedLength),
                ("actualLength", rgb24.Length),
                ("srcWidth", srcWidth),
                ("srcHeight", srcHeight));
        }

        var blockW = srcWidth / dstWidth;
        var blockH = srcHeight / dstHeight;
        // Custom intensities are already in [0, 1]; luminance sums are in [0, 255].
        var invNorm = pixelIntensity is null ? 1f / (blockW * blockH * 255f) : 1f / (blockW * blockH);
        var result = new float[dstWidth * dstHeight];

        for (var dy = 0; dy < dstHeight; dy++)
        {
            var syStart = dy * blockH;
            var dstRowOffset = dy * dstWidth;

            for (var dx = 0; dx < dstWidth; dx++)
            {
                var sxStart = dx * blockW;
                var sum = 0f;

                for (var by = 0; by < blockH; by++)
                {
                    var rowOffset = ((syStart + by) * srcWidth + sxStart) * 3;
                    for (var bx = 0; bx < blockW; bx++)
                    {
                        var pixelOffset = rowOffset + bx * 3;
                        var r = rgb24[pixelOffset];
                        var g = rgb24[pixelOffset + 1];
                        var b = rgb24[pixelOffset + 2];
                        sum += pixelIntensity is null
                            ? 0.299f * r + 0.587f * g + 0.114f * b
                            : pixelIntensity(r, g, b);
                    }
                }

                result[dstRowOffset + dx] = Math.Clamp(sum * invNorm, 0f, 1f);
            }
        }

        return result;
    }

    private VisualFrame BuildVisualFrame()
    {
        var pixels = new float[StackSize * _planeSize];
        for (var c = 0; c < StackSize; c++)
        {
            Array.Copy(_stack[c], 0, pixels, c * _planeSize, _planeSize);
        }

        return new VisualFrame(StackSize, TargetHeight, TargetWidth, pixels);
    }
}
