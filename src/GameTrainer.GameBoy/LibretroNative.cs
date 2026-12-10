using System.Buffers.Binary;
using System.Runtime.InteropServices;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.GameBoy;

internal static class LibretroPixelConverter
{
    public static void ConvertXrgb8888ToRgb24(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int pitchBytes,
        Span<byte> dst)
    {
        ValidateDimensions(src.Length, width, height, pitchBytes, bytesPerPixel: 4, dst.Length);

        var dstOffset = 0;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * pitchBytes;
            for (var x = 0; x < width; x++)
            {
                var px = rowOffset + x * 4;
                // Little-endian XRGB8888 (0xXXRRGGBB) is stored in memory as [B, G, R, X].
                dst[dstOffset + 0] = src[px + 2];
                dst[dstOffset + 1] = src[px + 1];
                dst[dstOffset + 2] = src[px + 0];
                dstOffset += 3;
            }
        }
    }

    public static void ConvertRgb565ToRgb24(
        ReadOnlySpan<byte> src,
        int width,
        int height,
        int pitchBytes,
        Span<byte> dst)
    {
        ValidateDimensions(src.Length, width, height, pitchBytes, bytesPerPixel: 2, dst.Length);

        var dstOffset = 0;
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * pitchBytes;
            for (var x = 0; x < width; x++)
            {
                var px = rowOffset + x * 2;
                var pixel = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(px, 2));
                var r5 = (pixel >> 11) & 0x1F;
                var g6 = (pixel >> 5) & 0x3F;
                var b5 = pixel & 0x1F;

                dst[dstOffset + 0] = (byte)((r5 << 3) | (r5 >> 2));
                dst[dstOffset + 1] = (byte)((g6 << 2) | (g6 >> 4));
                dst[dstOffset + 2] = (byte)((b5 << 3) | (b5 >> 2));
                dstOffset += 3;
            }
        }
    }

    private static void ValidateDimensions(
        int srcLength,
        int width,
        int height,
        int pitchBytes,
        int bytesPerPixel,
        int dstLength)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
        }

        var minRowBytes = checked(width * bytesPerPixel);
        if (pitchBytes < minRowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pitchBytes),
                pitchBytes,
                $"Pitch ({pitchBytes}) must be at least width * {bytesPerPixel} ({minRowBytes}).");
        }

        var requiredSrcBytes = checked((height - 1) * pitchBytes + minRowBytes);
        if (srcLength < requiredSrcBytes)
        {
            throw new ArgumentException(
                $"Source buffer length ({srcLength}) is smaller than required ({requiredSrcBytes}).",
                nameof(srcLength));
        }

        var requiredDstBytes = checked(width * height * 3);
        if (dstLength < requiredDstBytes)
        {
            throw new ArgumentException(
                $"Destination buffer length ({dstLength}) is smaller than required ({requiredDstBytes}).",
                nameof(dstLength));
        }
    }
}

internal sealed class LibretroInstanceLease : IDisposable
{
    private static int _active;
    private int _released;

    private LibretroInstanceLease()
    {
    }

    public static LibretroInstanceLease Acquire(string? corePath = null)
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    "Only one LibretroGameBoyCore instance may be active per process " +
                    "because libretro cores store global native state."),
                ErrorCodes.GbConcurrentInstance,
                ("corePath", corePath));
        }

        return new LibretroInstanceLease();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            Interlocked.Exchange(ref _active, 0);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct RetroGameInfo
{
    public IntPtr Path;
    public IntPtr Data;
    public nuint Size;
    public IntPtr Meta;
}

internal sealed class LibretroNative : IDisposable
{
    public const int RetroPixelFormat0Rgb1555 = 0;
    public const int RetroPixelFormatXrgb8888 = 1;
    public const int RetroPixelFormatRgb565 = 2;

    public const uint RetroEnvironmentGetCanDupe = 3;
    public const uint RetroEnvironmentGetSystemDirectory = 9;
    public const uint RetroEnvironmentSetPixelFormat = 10;
    public const uint RetroEnvironmentGetLogInterface = 27;
    public const uint RetroEnvironmentGetSaveDirectory = 31;

    public const uint RetroMemorySystemRam = 2;

    public const uint RetroDeviceJoypad = 1;
    public const uint RetroDeviceIdJoypadB = 0;
    public const uint RetroDeviceIdJoypadSelect = 2;
    public const uint RetroDeviceIdJoypadStart = 3;
    public const uint RetroDeviceIdJoypadUp = 4;
    public const uint RetroDeviceIdJoypadDown = 5;
    public const uint RetroDeviceIdJoypadLeft = 6;
    public const uint RetroDeviceIdJoypadRight = 7;
    public const uint RetroDeviceIdJoypadA = 8;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroEnvironmentCallback(uint cmd, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroVideoRefreshCallback(IntPtr data, uint width, uint height, nuint pitch);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroAudioSampleCallback(short left, short right);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate nuint RetroAudioSampleBatchCallback(IntPtr data, nuint frames);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroInputPollCallback();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate short RetroInputStateCallback(uint port, uint device, uint index, uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroLogPrintfCallback(int level, IntPtr fmt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroInitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroDeinitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetEnvironmentDelegate(RetroEnvironmentCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetVideoRefreshDelegate(RetroVideoRefreshCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetAudioSampleDelegate(RetroAudioSampleCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetAudioSampleBatchDelegate(RetroAudioSampleBatchCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetInputPollDelegate(RetroInputPollCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroSetInputStateDelegate(RetroInputStateCallback cb);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroLoadGameDelegate(ref RetroGameInfo game);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroUnloadGameDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void RetroRunDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate nuint RetroSerializeSizeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroSerializeDelegate(IntPtr data, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool RetroUnserializeDelegate(IntPtr data, nuint size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr RetroGetMemoryDataDelegate(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate nuint RetroGetMemorySizeDelegate(uint id);

    private IntPtr _handle;

    public RetroInitDelegate Init { get; }
    public RetroDeinitDelegate Deinit { get; }
    public RetroSetEnvironmentDelegate SetEnvironment { get; }
    public RetroSetVideoRefreshDelegate SetVideoRefresh { get; }
    public RetroSetAudioSampleDelegate SetAudioSample { get; }
    public RetroSetAudioSampleBatchDelegate SetAudioSampleBatch { get; }
    public RetroSetInputPollDelegate SetInputPoll { get; }
    public RetroSetInputStateDelegate SetInputState { get; }
    public RetroLoadGameDelegate LoadGame { get; }
    public RetroUnloadGameDelegate UnloadGame { get; }
    public RetroRunDelegate Run { get; }
    public RetroSerializeSizeDelegate SerializeSize { get; }
    public RetroSerializeDelegate Serialize { get; }
    public RetroUnserializeDelegate Unserialize { get; }
    public RetroGetMemoryDataDelegate GetMemoryData { get; }
    public RetroGetMemorySizeDelegate GetMemorySize { get; }

    private LibretroNative(IntPtr handle, string coreLibraryPath)
    {
        _handle = handle;
        try
        {
            Init = Bind<RetroInitDelegate>(handle, "retro_init");
            Deinit = Bind<RetroDeinitDelegate>(handle, "retro_deinit");
            SetEnvironment = Bind<RetroSetEnvironmentDelegate>(handle, "retro_set_environment");
            SetVideoRefresh = Bind<RetroSetVideoRefreshDelegate>(handle, "retro_set_video_refresh");
            SetAudioSample = Bind<RetroSetAudioSampleDelegate>(handle, "retro_set_audio_sample");
            SetAudioSampleBatch = Bind<RetroSetAudioSampleBatchDelegate>(handle, "retro_set_audio_sample_batch");
            SetInputPoll = Bind<RetroSetInputPollDelegate>(handle, "retro_set_input_poll");
            SetInputState = Bind<RetroSetInputStateDelegate>(handle, "retro_set_input_state");
            LoadGame = Bind<RetroLoadGameDelegate>(handle, "retro_load_game");
            UnloadGame = Bind<RetroUnloadGameDelegate>(handle, "retro_unload_game");
            Run = Bind<RetroRunDelegate>(handle, "retro_run");
            SerializeSize = Bind<RetroSerializeSizeDelegate>(handle, "retro_serialize_size");
            Serialize = Bind<RetroSerializeDelegate>(handle, "retro_serialize");
            Unserialize = Bind<RetroUnserializeDelegate>(handle, "retro_unserialize");
            GetMemoryData = Bind<RetroGetMemoryDataDelegate>(handle, "retro_get_memory_data");
            GetMemorySize = Bind<RetroGetMemorySizeDelegate>(handle, "retro_get_memory_size");
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or ArgumentException or InvalidOperationException)
        {
            NativeLibrary.Free(handle);
            _handle = IntPtr.Zero;
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Libretro core '{coreLibraryPath}' is missing required exports: {ex.Message}", ex),
                ErrorCodes.GbCoreLoadFailed,
                ("corePath", coreLibraryPath));
        }
    }

    public static LibretroNative Load(string coreLibraryPath)
    {
        IntPtr handle;
        try
        {
            handle = NativeLibrary.Load(coreLibraryPath);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or FileLoadException
                                       or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Failed to load native libretro core '{coreLibraryPath}': {ex.Message}", ex),
                ErrorCodes.GbCoreLoadFailed,
                ("corePath", coreLibraryPath));
        }

        return new LibretroNative(handle, coreLibraryPath);
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            NativeLibrary.Free(handle);
        }
    }

    private static T Bind<T>(IntPtr handle, string exportName)
        where T : Delegate
    {
        var ptr = NativeLibrary.GetExport(handle, exportName);
        return Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }
}
