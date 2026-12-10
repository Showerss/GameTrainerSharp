using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;

namespace GameTrainer.Tests.GameBoy;

public sealed class FramePreprocessorTests
{
    [Fact]
    public void DownsampleRgb24ToGrayscale_AveragesBlocksIntoNormalized0To1Range()
    {
        var white = CreateSolidRgb24(IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 255, 255, 255);
        var black = CreateSolidRgb24(IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 0, 0, 0);

        var whiteGray = FramePreprocessor.DownsampleRgb24ToGrayscale(
            white, IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 40, 36);
        var blackGray = FramePreprocessor.DownsampleRgb24ToGrayscale(
            black, IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 40, 36);

        Assert.Equal(40 * 36, whiteGray.Length);
        Assert.Equal(40 * 36, blackGray.Length);
        Assert.All(whiteGray, v => Assert.Equal(1.0f, v, 5));
        Assert.All(blackGray, v => Assert.Equal(0.0f, v, 5));
    }

    [Fact]
    public void DownsampleRgb24ToGrayscale_UsesRec601LuminanceAndBlockAveraging()
    {
        // 4x4 source downsampled to 1x1:
        // Top half (8 pixels) pure red (255,0,0) -> luminance 0.299
        // Bottom half (8 pixels) pure green (0,255,0) -> luminance 0.587
        // Average luminance = (0.299 + 0.587) / 2 = 0.443
        var rgb24 = new byte[4 * 4 * 3];
        for (var i = 0; i < 8; i++)
        {
            rgb24[i * 3] = 255;
        }
        for (var i = 8; i < 16; i++)
        {
            rgb24[i * 3 + 1] = 255;
        }

        var gray = FramePreprocessor.DownsampleRgb24ToGrayscale(rgb24, 4, 4, 1, 1);

        Assert.Single(gray);
        Assert.Equal((0.299f + 0.587f) / 2f, gray[0], 5);
    }

    [Fact]
    public void DownsampleRgb24ToGrayscale_UsesCustomPixelIntensity_WhenProvided()
    {
        var rgb = CreateSolidRgb24(IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 255, 255, 255);
        // Paint the left 4x4 block red; the custom mapping lights up only pure red.
        for (var y = 0; y < 4; y++)
        for (var x = 0; x < 4; x++)
        {
            var i = (y * IGameBoyCore.ScreenWidth + x) * 3;
            rgb[i] = 231;
            rgb[i + 1] = 82;
            rgb[i + 2] = 0;
        }

        static float RedOnly(byte r, byte g, byte b) => r > 150 && g < 120 ? 1f : 0f;

        var mapped = FramePreprocessor.DownsampleRgb24ToGrayscale(
            rgb, IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 40, 36, RedOnly);
        var luminance = FramePreprocessor.DownsampleRgb24ToGrayscale(
            rgb, IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 40, 36);

        Assert.Equal(1f, mapped[0], precision: 5);
        Assert.Equal(0f, mapped[1], precision: 5);
        Assert.Equal(1f, luminance[1], precision: 5);
        Assert.InRange(luminance[0], 0.40f, 0.50f);
    }

    [Fact]
    public void FramePreprocessor_AppliesConfiguredPixelIntensity_OnResetAndPush()
    {
        var preprocessor = new FramePreprocessor(stackSize: 2, pixelIntensity: (_, _, _) => 0.25f);
        var white = CreateSolidRgb24(IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 255, 255, 255);

        Assert.All(preprocessor.Reset(white).Pixels, v => Assert.Equal(0.25f, v, precision: 5));
        Assert.All(preprocessor.Push(white).Pixels, v => Assert.Equal(0.25f, v, precision: 5));
    }

    [Fact]
    public void FramePreprocessor_ResetFillsStack_AndPushShiftsOldestFrameOut()
    {
        var preprocessor = new FramePreprocessor(stackSize: 4, targetWidth: 40, targetHeight: 36);
        const byte lowIntensity = 51; // 51 / 255 == 0.2f
        const byte highIntensity = 204; // 204 / 255 == 0.8f
        var frameLow = CreateSolidRgb24(
            IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, lowIntensity, lowIntensity, lowIntensity);
        var frameHigh = CreateSolidRgb24(
            IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, highIntensity, highIntensity, highIntensity);

        var resetFrame = preprocessor.Reset(frameLow);

        Assert.Equal(4, resetFrame.Channels);
        Assert.Equal(36, resetFrame.Height);
        Assert.Equal(40, resetFrame.Width);
        Assert.Equal(4 * 36 * 40, resetFrame.Pixels.Length);
        Assert.All(resetFrame.Pixels, v => Assert.Equal(0.2f, v, 5));

        var pushedFrame = preprocessor.Push(frameHigh);

        Assert.Equal(4, pushedFrame.Channels);
        Assert.Equal(36, pushedFrame.Height);
        Assert.Equal(40, pushedFrame.Width);
        var planeSize = 36 * 40;
        for (var c = 0; c < 3; c++)
        {
            var slice = pushedFrame.Pixels.AsSpan(c * planeSize, planeSize);
            foreach (var v in slice)
            {
                Assert.Equal(0.2f, v, 5);
            }
        }
        foreach (var v in pushedFrame.Pixels.AsSpan(3 * planeSize, planeSize))
        {
            Assert.Equal(0.8f, v, 5);
        }

        // Mutating the returned VisualFrame must not affect subsequent Push outputs.
        pushedFrame.Pixels[0] = 999f;
        var nextFrame = preprocessor.Push(frameLow);
        Assert.Equal(0.2f, nextFrame.Pixels[0], 5);
        Assert.Equal(0.8f, nextFrame.Pixels[2 * planeSize], 5);
        Assert.Equal(0.2f, nextFrame.Pixels[3 * planeSize], 5);
    }

    [Fact]
    public void DownsampleRgb24ToGrayscale_RejectsWrongBufferLength()
    {
        var tooShort = new byte[100];

        var ex = Assert.Throws<ArgumentException>(() =>
            FramePreprocessor.DownsampleRgb24ToGrayscale(
                tooShort, IGameBoyCore.ScreenWidth, IGameBoyCore.ScreenHeight, 40, 36));

        Assert.Equal(ErrorCodes.ObsShapeInvalid, ErrorDiagnostic.Code(ex));
    }

    [Fact]
    public void DownsampleRgb24ToGrayscale_RejectsNonDivisibleDimensions()
    {
        var rgb24 = new byte[160 * 144 * 3];

        var ex = Assert.Throws<ArgumentException>(() =>
            FramePreprocessor.DownsampleRgb24ToGrayscale(rgb24, 160, 144, 30, 36));

        Assert.Equal(ErrorCodes.ObsShapeInvalid, ErrorDiagnostic.Code(ex));
    }

    [Theory]
    [InlineData(0, 40, 36)]
    [InlineData(-1, 40, 36)]
    [InlineData(4, 0, 36)]
    [InlineData(4, 40, 0)]
    public void FramePreprocessor_RejectsInvalidConstructorDimensions(int stackSize, int targetWidth, int targetHeight)
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FramePreprocessor(stackSize, targetWidth, targetHeight));

        Assert.Equal(ErrorCodes.ObsShapeInvalid, ErrorDiagnostic.Code(ex));
    }

    [Fact]
    public void FakeGameBoyCore_SaveAndLoadStateRestoresWramFramebufferAndCounters()
    {
        using var core = new FakeGameBoyCore();
        core.LoadRom([0x01, 0x02, 0x03]);
        core.Wram[0x10] = 0x42;
        core.FillFramebuffer(10, 20, 30);
        core.SetButtons(GameBoyButtons.Up | GameBoyButtons.A);
        core.StepFrame();

        var saved = core.SaveState();

        core.Wram[0x10] = 0x99;
        core.FillFramebuffer(200, 210, 220);
        core.SetButtons(GameBoyButtons.Down);
        core.StepFrame();

        Assert.Equal(2, core.FrameCount);
        Assert.Equal(0x99, core.ReadWram()[0x10]);

        core.LoadState(saved);

        Assert.Equal(1, core.FrameCount);
        Assert.Equal(0x42, core.ReadWram()[0x10]);
        Assert.Equal(GameBoyButtons.Up | GameBoyButtons.A, core.CurrentButtons);

        var fb = new byte[IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight * 3];
        core.CopyFramebufferRgb24(fb);
        Assert.Equal(10, fb[0]);
        Assert.Equal(20, fb[1]);
        Assert.Equal(30, fb[2]);
    }

    private static byte[] CreateSolidRgb24(int width, int height, byte r, byte g, byte b)
    {
        var bytes = new byte[width * height * 3];
        for (var i = 0; i < bytes.Length; i += 3)
        {
            bytes[i] = r;
            bytes[i + 1] = g;
            bytes[i + 2] = b;
        }
        return bytes;
    }
}
