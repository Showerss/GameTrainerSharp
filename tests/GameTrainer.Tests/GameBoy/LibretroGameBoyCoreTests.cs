using GameTrainer.Core.Diagnostics;
using GameTrainer.GameBoy;

namespace GameTrainer.Tests.GameBoy;

[Collection("LibretroCore")]
public sealed class LibretroGameBoyCoreTests
{
    [Fact]
    public void PixelConverter_ConvertsXrgb8888AndRgb565WithPitchPaddingToRgb24()
    {
        const int width = 3;
        const int height = 2;

        // XRGB8888 (little-endian: B, G, R, X) with 4 bytes of padding per row (pitch = 16 instead of 12)
        const int xrgbPitch = width * 4 + 4;
        var xrgbSrc = new byte[xrgbPitch * height];

        // Row 0: Red (255, 0, 0), Green (0, 255, 0), Blue (0, 0, 255)
        WriteXrgb8888(xrgbSrc, 0 * xrgbPitch + 0, r: 255, g: 0, b: 0);
        WriteXrgb8888(xrgbSrc, 0 * xrgbPitch + 4, r: 0, g: 255, b: 0);
        WriteXrgb8888(xrgbSrc, 0 * xrgbPitch + 8, r: 0, g: 0, b: 255);
        // Padding bytes on row 0 (must be ignored)
        xrgbSrc[0 * xrgbPitch + 12] = 0xAA;
        xrgbSrc[0 * xrgbPitch + 13] = 0xBB;
        xrgbSrc[0 * xrgbPitch + 14] = 0xCC;
        xrgbSrc[0 * xrgbPitch + 15] = 0xDD;

        // Row 1: White (255, 255, 255), Mid (0x12, 0x34, 0x56), Black (0, 0, 0)
        WriteXrgb8888(xrgbSrc, 1 * xrgbPitch + 0, r: 255, g: 255, b: 255);
        WriteXrgb8888(xrgbSrc, 1 * xrgbPitch + 4, r: 0x12, g: 0x34, b: 0x56);
        WriteXrgb8888(xrgbSrc, 1 * xrgbPitch + 8, r: 0, g: 0, b: 0);

        var xrgbDst = new byte[width * height * 3];
        LibretroPixelConverter.ConvertXrgb8888ToRgb24(xrgbSrc, width, height, xrgbPitch, xrgbDst);

        Assert.Equal(
            new byte[]
            {
                255, 0, 0,       0, 255, 0,       0, 0, 255,
                255, 255, 255,   0x12, 0x34, 0x56, 0, 0, 0
            },
            xrgbDst);

        // RGB565 (little-endian uint16: RRRRRGGGGGGBBBBB) with 4 bytes of padding per row (pitch = 10 instead of 6)
        const int rgb565Pitch = width * 2 + 4;
        var rgb565Src = new byte[rgb565Pitch * height];

        // Row 0: Pure Red (0xF800), Pure Green (0x07E0), Pure Blue (0x001F)
        WriteRgb565(rgb565Src, 0 * rgb565Pitch + 0, 0xF800);
        WriteRgb565(rgb565Src, 0 * rgb565Pitch + 2, 0x07E0);
        WriteRgb565(rgb565Src, 0 * rgb565Pitch + 4, 0x001F);
        // Padding bytes on row 0 (must be ignored)
        rgb565Src[0 * rgb565Pitch + 6] = 0xDE;
        rgb565Src[0 * rgb565Pitch + 7] = 0xAD;
        rgb565Src[0 * rgb565Pitch + 8] = 0xBE;
        rgb565Src[0 * rgb565Pitch + 9] = 0xEF;

        // Row 1: White (0xFFFF), Black (0x0000), Cyan (0x07FF)
        WriteRgb565(rgb565Src, 1 * rgb565Pitch + 0, 0xFFFF);
        WriteRgb565(rgb565Src, 1 * rgb565Pitch + 2, 0x0000);
        WriteRgb565(rgb565Src, 1 * rgb565Pitch + 4, 0x07FF);

        var rgb565Dst = new byte[width * height * 3];
        LibretroPixelConverter.ConvertRgb565ToRgb24(rgb565Src, width, height, rgb565Pitch, rgb565Dst);

        Assert.Equal(
            new byte[]
            {
                255, 0, 0,       0, 255, 0,     0, 0, 255,
                255, 255, 255,   0, 0, 0,       0, 255, 255
            },
            rgb565Dst);
    }

    [Fact]
    public void Constructor_ThrowsGbCoreLoadFailed_ForMissingOrCorruptLibraryPath()
    {
        var missingPath = Path.Combine(
            Directory.GetCurrentDirectory(),
            $"nonexistent_sameboy_{Guid.NewGuid():N}.dll");

        var missingEx = Assert.Throws<InvalidOperationException>(() => new LibretroGameBoyCore(missingPath));
        Assert.Equal(ErrorCodes.GbCoreLoadFailed, ErrorDiagnostic.Code(missingEx));

        var corruptPath = Path.Combine(
            Directory.GetCurrentDirectory(),
            $"corrupt_sameboy_{Guid.NewGuid():N}.bin");
        try
        {
            File.WriteAllText(corruptPath, "not a valid native library binary");

            var corruptEx = Assert.Throws<InvalidOperationException>(() => new LibretroGameBoyCore(corruptPath));
            Assert.Equal(ErrorCodes.GbCoreLoadFailed, ErrorDiagnostic.Code(corruptEx));
        }
        finally
        {
            if (File.Exists(corruptPath))
            {
                File.Delete(corruptPath);
            }
        }
    }

    [Fact]
    public void ActiveInstanceGuard_ThrowsGbConcurrentInstance_WhenSecondCoreOpened()
    {
        using (var firstLease = LibretroInstanceLease.Acquire("first.dll"))
        {
            var leaseEx = Assert.Throws<InvalidOperationException>(() => LibretroInstanceLease.Acquire("second.dll"));
            Assert.Equal(ErrorCodes.GbConcurrentInstance, ErrorDiagnostic.Code(leaseEx));

            // Attempting to construct a LibretroGameBoyCore while a lease is active also fails fast
            // with GbConcurrentInstance
            var coreEx = Assert.Throws<InvalidOperationException>(() => new LibretroGameBoyCore("second.dll"));
            Assert.Equal(ErrorCodes.GbConcurrentInstance, ErrorDiagnostic.Code(coreEx));
        }

        // After disposing the first lease, acquiring a new lease succeeds
        using var nextLease = LibretroInstanceLease.Acquire("third.dll");
        Assert.NotNull(nextLease);
    }

    [Fact]
    public void ResolveDefaultCorePath_PrefersOverrideAndChecksArtifactsDirectory()
    {
        var overridePath = Path.Combine(Directory.GetCurrentDirectory(), "custom_sameboy.dll");
        Assert.Equal(Path.GetFullPath(overridePath), LibretroGameBoyCore.ResolveDefaultCorePath(overridePath));

        var scratchRoot = Path.Combine(Directory.GetCurrentDirectory(), $"gb_core_resolve_{Guid.NewGuid():N}");
        var expectedName = OperatingSystem.IsWindows()
            ? "sameboy_libretro.dll"
            : OperatingSystem.IsMacOS()
                ? "sameboy_libretro.dylib"
                : "sameboy_libretro.so";
        var expectedPath = Path.Combine(scratchRoot, "artifacts", "emulators", "sameboy", expectedName);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(expectedPath)!);
            File.WriteAllBytes(expectedPath, [0x00]);

            var resolved = LibretroGameBoyCore.ResolveDefaultCorePath(overridePath: null, rootDirectory: scratchRoot);
            Assert.Equal(expectedPath, resolved);
        }
        finally
        {
            if (Directory.Exists(scratchRoot))
            {
                Directory.Delete(scratchRoot, recursive: true);
            }
        }
    }

    private static void WriteXrgb8888(byte[] buffer, int offset, byte r, byte g, byte b)
    {
        buffer[offset + 0] = b;
        buffer[offset + 1] = g;
        buffer[offset + 2] = r;
        buffer[offset + 3] = 0xFF;
    }

    private static void WriteRgb565(byte[] buffer, int offset, ushort pixel)
    {
        buffer[offset + 0] = (byte)(pixel & 0xFF);
        buffer[offset + 1] = (byte)((pixel >> 8) & 0xFF);
    }
}
