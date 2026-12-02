using GameTrainer.Core;
using GameTrainer.Live;

namespace GameTrainer.Tests;

public class VisualObservationBuilderTests
{
    [Fact]
    public void Padded_nonsquare_bgra_rows_become_normalized_rgb_planes_without_mutating_source()
    {
        var frame = new Frame(
        [
            0, 0, 255, 0, 0, 255, 0, 17, 255, 0, 0, 255, 201, 202, 203, 204,
            192, 128, 64, 99, 255, 255, 255, 0, 0, 0, 0, 255, 205, 206, 207, 208
        ], 3, 2, 16);
        var original = (byte[])frame.Bgra.Clone();

        var result = VisualObservationBuilder.Build(frame, null, Spec(2, 3));

        Assert.Equal((3, 2, 3), (result.Channels, result.Height, result.Width));
        AssertPixels(
        [
            1, 0, 0, 64f / 255, 1, 0,
            0, 1, 0, 128f / 255, 1, 0,
            0, 0, 1, 192f / 255, 1, 0
        ], result.Pixels);
        Assert.Equal(original, frame.Bgra);
    }

    [Fact]
    public void Downscaling_red_green_blue_white_to_one_pixel_averages_all_source_pixels()
    {
        var frame = new Frame(
            [0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0], 2, 2, 8);

        var result = VisualObservationBuilder.Build(frame, null, Spec(1, 1));

        AssertPixels([0.5f, 0.5f, 0.5f], result.Pixels);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fractional_downscale_weights_partial_source_pixels_on_either_axis(bool vertical)
    {
        var frame = new Frame([0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0],
            vertical ? 1 : 3, vertical ? 3 : 1, vertical ? 4 : 12);

        var result = VisualObservationBuilder.Build(frame, null,
            vertical ? Spec(2, 1) : Spec(1, 2));

        AssertPixels([2f / 3, 0, 1f / 3, 1f / 3, 0, 2f / 3], result.Pixels);
    }

    [Fact]
    public void Fractional_upscale_blends_source_pixels_crossing_target_boundaries()
    {
        var frame = new Frame([0, 0, 255, 0, 255, 0, 0, 0], 2, 1, 8);

        var result = VisualObservationBuilder.Build(frame, null, Spec(1, 3));

        AssertPixels([1, 0.5f, 0, 0, 0, 0, 0, 0.5f, 1], result.Pixels);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 5)]
    public void Upscaling_one_pixel_preserves_color_and_finite_normalized_values(int height, int width)
    {
        var frame = new Frame([192, 128, 64, 0], 1, 1, 4);

        var result = VisualObservationBuilder.Build(frame, null, Spec(height, width));

        Assert.Equal((3, height, width), (result.Channels, result.Height, result.Width));
        var planeSize = height * width;
        Assert.Equal(3 * planeSize, result.Pixels.Length);
        Assert.All(result.Pixels.Take(planeSize), value => Assert.Equal(64f / 255, value, 6));
        Assert.All(result.Pixels.Skip(planeSize).Take(planeSize), value => Assert.Equal(128f / 255, value, 6));
        Assert.All(result.Pixels.Skip(2 * planeSize), value => Assert.Equal(192f / 255, value, 6));
        Assert.All(result.Pixels, value =>
        {
            Assert.True(float.IsFinite(value));
            Assert.InRange(value, 0f, 1f);
        });
    }

    [Fact]
    public void Offset_nonsquare_crop_includes_last_row_and_column_and_ignores_outside_pixels()
    {
        var pixels = Enumerable.Repeat((byte)255, 60).ToArray();
        pixels[48] = 0;
        pixels[49] = 0;
        pixels[50] = 255;
        pixels[52] = 0;
        pixels[53] = 255;
        pixels[54] = 0;
        var frame = new Frame(pixels, 4, 3, 20);

        var result = VisualObservationBuilder.Build(frame, new PixelRect(2, 2, 2, 1), Spec(1, 2));

        AssertPixels([1, 0, 0, 1, 0, 0], result.Pixels);
    }

    [Fact]
    public void Cropped_resize_averages_only_the_selected_region()
    {
        var frame = new Frame([255, 255, 255, 0, 0, 0, 255, 0, 255, 0, 0, 0], 3, 1, 12);

        var result = VisualObservationBuilder.Build(frame, new PixelRect(1, 0, 2, 1), Spec(1, 1));

        AssertPixels([0.5f, 0, 0.5f], result.Pixels);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 3)]
    [InlineData(101, 97)]
    public void Source_size_does_not_change_advertised_observation_shape(int width, int height)
    {
        var frame = new Frame(new byte[width * height * 4], width, height, width * 4);
        var spec = new EnvironmentSpec(-1, 3, 84, 84, -1, null!);

        var result = VisualObservationBuilder.Build(frame, null, spec);

        Assert.Equal((3, 84, 84), (result.Channels, result.Height, result.Width));
        Assert.Equal(3 * 84 * 84, result.Pixels.Length);
        Assert.All(result.Pixels, value => Assert.Equal(0f, value));
    }

    [Theory]
    [InlineData(-1, 0, 1, 1)]
    [InlineData(0, -1, 1, 1)]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 0, 1, 0)]
    [InlineData(0, 0, -1, 1)]
    [InlineData(0, 0, 1, -1)]
    [InlineData(2, 0, 1, 1)]
    [InlineData(0, 2, 1, 1)]
    [InlineData(1, 0, 2, 1)]
    [InlineData(0, 1, 1, 2)]
    [InlineData(int.MaxValue, 0, 1, 1)]
    [InlineData(0, int.MaxValue, 1, 1)]
    [InlineData(1, 0, int.MaxValue, 1)]
    [InlineData(0, 1, 1, int.MaxValue)]
    public void Invalid_crop_is_rejected_instead_of_clamped_or_read(int x, int y, int width, int height)
    {
        var frame = new Frame(new byte[16], 2, 2, 8);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            VisualObservationBuilder.Build(frame, new PixelRect(x, y, width, height), Spec(1, 1)));

        Assert.Equal("region", exception.ParamName);
        Assert.Equal("OBS_REGION_INVALID", exception.Data["GameTrainer.ErrorCode"]);
        Assert.Equal(2, exception.Data["GameTrainer.Context.frameWidth"]);
        Assert.Equal(width, exception.Data["GameTrainer.Context.cropWidth"]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void Unsupported_channel_counts_are_rejected(int channels)
    {
        var frame = new Frame([0, 0, 0, 0], 1, 1, 4);

        var exception = Assert.Throws<ArgumentException>(() =>
            VisualObservationBuilder.Build(frame, null, Spec(1, 1) with { VisualChannels = channels }));

        Assert.Equal("spec", exception.ParamName);
        Assert.Equal("OBS_SHAPE_INVALID", exception.Data["GameTrainer.ErrorCode"]);
        Assert.Equal(channels, exception.Data["GameTrainer.Context.channels"]);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(50_000, 50_000)]
    [InlineData(1, int.MaxValue)]
    [InlineData(int.MaxValue, 1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void Invalid_or_overflowing_target_dimensions_are_rejected_before_allocation(int height, int width)
    {
        var frame = new Frame([0, 0, 0, 0], 1, 1, 4);

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            VisualObservationBuilder.Build(frame, null, Spec(height, width)));

        Assert.Equal("spec", exception.ParamName);
        Assert.Equal("OBS_SHAPE_INVALID", exception.Data["GameTrainer.ErrorCode"]);
        Assert.Equal(height, exception.Data["GameTrainer.Context.height"]);
        Assert.Equal(width, exception.Data["GameTrainer.Context.width"]);
    }

    [Fact]
    public void Null_frame_is_rejected_explicitly()
    {
        var exception = Assert.Throws<ArgumentNullException>(() =>
            VisualObservationBuilder.Build(null!, null, Spec(1, 1)));

        Assert.Equal("frame", exception.ParamName);
    }

    [Fact]
    public void Null_spec_is_rejected_explicitly()
    {
        var frame = new Frame([0, 0, 0, 0], 1, 1, 4);

        var exception = Assert.Throws<ArgumentNullException>(() =>
            VisualObservationBuilder.Build(frame, null, null!));

        Assert.Equal("spec", exception.ParamName);
    }

    private static EnvironmentSpec Spec(int height, int width) => new(0, 3, height, width, 1, ["Move"]);

    private static void AssertPixels(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var index = 0; index < expected.Length; index++)
            Assert.Equal(expected[index], actual[index], 6);
    }
}
