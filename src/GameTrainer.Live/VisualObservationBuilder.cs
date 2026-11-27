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

        var crop = region ?? new PixelRect(0, 0, frame.Width, frame.Height);
        if (crop.X < 0 || crop.Y < 0 || crop.Width <= 0 || crop.Height <= 0
            || (long)crop.X + crop.Width > frame.Width
            || (long)crop.Y + crop.Height > frame.Height)
            throw ErrorDiagnostic.Annotate(
                new ArgumentOutOfRangeException(nameof(region), "Region must be nonempty and inside the frame."),
                ErrorCodes.ObsRegionInvalid, ("frameWidth", frame.Width), ("frameHeight", frame.Height),
                ("cropX", crop.X), ("cropY", crop.Y), ("cropWidth", crop.Width), ("cropHeight", crop.Height));

        var planeSize = (int)planeLength;
        var pixels = new float[3 * planeSize];
        var horizontalScale = (double)crop.Width / spec.VisualWidth;
        var verticalScale = (double)crop.Height / spec.VisualHeight;

        for (var y = 0; y < spec.VisualHeight; y++)
        {
            var top = y * verticalScale;
            var bottom = Math.Min(crop.Height, (y + 1) * verticalScale);
            var firstRow = (int)Math.Floor(top);
            var endRow = Math.Min(crop.Height, (int)Math.Ceiling(bottom));

            for (var x = 0; x < spec.VisualWidth; x++)
            {
                var left = x * horizontalScale;
                var right = Math.Min(crop.Width, (x + 1) * horizontalScale);
                var firstColumn = (int)Math.Floor(left);
                var endColumn = Math.Min(crop.Width, (int)Math.Ceiling(right));
                double red = 0, green = 0, blue = 0;

                // Integrate each source pixel's overlap with the target pixel's source-area footprint.
                for (var sourceY = firstRow; sourceY < endRow; sourceY++)
                {
                    var verticalOverlap = Math.Min(bottom, sourceY + 1) - Math.Max(top, sourceY);
                    var rowOffset = (crop.Y + sourceY) * frame.Stride;
                    for (var sourceX = firstColumn; sourceX < endColumn; sourceX++)
                    {
                        var horizontalOverlap = Math.Min(right, sourceX + 1) - Math.Max(left, sourceX);
                        var weight = horizontalOverlap * verticalOverlap;
                        var offset = rowOffset + (crop.X + sourceX) * 4;
                        blue += frame.Bgra[offset] * weight;
                        green += frame.Bgra[offset + 1] * weight;
                        red += frame.Bgra[offset + 2] * weight;
                    }
                }

                var normalizedArea = (right - left) * (bottom - top) * 255;
                var index = y * spec.VisualWidth + x;
                pixels[index] = (float)(red / normalizedArea);
                pixels[planeSize + index] = (float)(green / normalizedArea);
                pixels[2 * planeSize + index] = (float)(blue / normalizedArea);
            }
        }

        return new VisualFrame(3, spec.VisualHeight, spec.VisualWidth, pixels);
    }
}
