using GameTrainer.Core;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Live;

/// <summary>
/// Projects captured BGRA pixels into normalized RGB visual observations.
/// </summary>
public static class VisualObservationBuilder
{
    /// <summary>
    /// Crops the frame (or uses the whole frame for a null region) and area-resizes it
    /// to the specification's three-channel CHW shape without modifying source pixels.
    /// </summary>
    /// <exception cref="ArgumentNullException">The frame or specification is null.</exception>
    /// <exception cref="ArgumentException">The specification does not request three RGB channels.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The region is empty or outside the frame, or the target dimensions are nonpositive
    /// or exceed the supported output array length.
    /// </exception>
    public static VisualFrame Build(Frame frame, PixelRect? region, EnvironmentSpec spec)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(spec);
        var planeSize = ValidateTargetShape(spec);
        var crop = ResolveCrop(frame, region);
        var pixels = AreaResize(frame, crop, spec.VisualWidth, spec.VisualHeight, planeSize);
        return new VisualFrame(3, spec.VisualHeight, spec.VisualWidth, pixels);
    }

    private static int ValidateTargetShape(EnvironmentSpec spec)
    {
        if (spec.VisualChannels != 3)
            throw ErrorDiagnostic.Annotate(
                new ArgumentException("Visual observations require three RGB channels.", nameof(spec)),
                ErrorCodes.ObsShapeInvalid, ("channels", spec.VisualChannels), ("expectedChannels", 3));
        if (spec.VisualHeight <= 0 || spec.VisualWidth <= 0)
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(spec), "Target dimensions must be positive."),
                ErrorCodes.ObsShapeInvalid, ("height", spec.VisualHeight), ("width", spec.VisualWidth));

        var planeLength = (long)spec.VisualHeight * spec.VisualWidth;
        if (planeLength > Array.MaxLength / 3)
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(spec), "Target dimensions exceed the output array limit."),
                ErrorCodes.ObsShapeInvalid, ("height", spec.VisualHeight), ("width", spec.VisualWidth));
        return (int)planeLength;
    }

    private static PixelRect ResolveCrop(Frame frame, PixelRect? region)
    {
        var crop = new PixelRect(0, 0, frame.Width, frame.Height);
        if (region is PixelRect requested)
            crop = requested;

        var insideFrame = crop.X >= 0 && crop.Y >= 0 && crop.Width > 0 && crop.Height > 0
            && (long)crop.X + crop.Width <= frame.Width
            && (long)crop.Y + crop.Height <= frame.Height;
        if (!insideFrame)
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(region), "Region must be nonempty and inside the frame."),
                ErrorCodes.ObsRegionInvalid, ("frameWidth", frame.Width), ("frameHeight", frame.Height),
                ("cropX", crop.X), ("cropY", crop.Y), ("cropWidth", crop.Width), ("cropHeight", crop.Height));
        return crop;
    }

    private static float[] AreaResize(Frame frame, PixelRect crop, int targetWidth, int targetHeight, int planeSize)
    {
        var pixels = new float[3 * planeSize];
        var horizontalScale = (double)crop.Width / targetWidth;
        var verticalScale = (double)crop.Height / targetHeight;

        for (var y = 0; y < targetHeight; y++)
        {
            var top = y * verticalScale;
            var bottom = Math.Min(crop.Height, (y + 1) * verticalScale);
            for (var x = 0; x < targetWidth; x++)
            {
                var left = x * horizontalScale;
                var right = Math.Min(crop.Width, (x + 1) * horizontalScale);
                IntegrateFootprint(frame, crop, left, right, top, bottom, out var red, out var green, out var blue);

                var normalizedArea = (right - left) * (bottom - top) * 255;
                var index = y * targetWidth + x;
                pixels[index] = (float)(red / normalizedArea);
                pixels[planeSize + index] = (float)(green / normalizedArea);
                pixels[2 * planeSize + index] = (float)(blue / normalizedArea);
            }
        }

        return pixels;
    }

    /// <summary>
    /// Sums each crop pixel's BGRA channels weighted by its overlap with the target pixel's footprint.
    /// </summary>
    private static void IntegrateFootprint(Frame frame, PixelRect crop, double left, double right,
        double top, double bottom, out double red, out double green, out double blue)
    {
        var firstRow = (int)Math.Floor(top);
        var endRow = Math.Min(crop.Height, (int)Math.Ceiling(bottom));
        var firstColumn = (int)Math.Floor(left);
        var endColumn = Math.Min(crop.Width, (int)Math.Ceiling(right));
        double redSum = 0, greenSum = 0, blueSum = 0;

        for (var sourceY = firstRow; sourceY < endRow; sourceY++)
        {
            var verticalOverlap = Math.Min(bottom, sourceY + 1) - Math.Max(top, sourceY);
            var rowOffset = (crop.Y + sourceY) * frame.Stride;
            for (var sourceX = firstColumn; sourceX < endColumn; sourceX++)
            {
                var horizontalOverlap = Math.Min(right, sourceX + 1) - Math.Max(left, sourceX);
                var weight = horizontalOverlap * verticalOverlap;
                var offset = rowOffset + (crop.X + sourceX) * 4;
                blueSum += frame.Bgra[offset] * weight;
                greenSum += frame.Bgra[offset + 1] * weight;
                redSum += frame.Bgra[offset + 2] * weight;
            }
        }

        red = redSum;
        green = greenSum;
        blue = blueSum;
    }
}
