using System.Runtime.InteropServices;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.GameBoy;

/// <summary>
/// Headless Game Boy emulator host backed by a native libretro core (such as MIT-licensed <c>sameboy_libretro</c>)
/// loaded dynamically via <see cref="NativeLibrary"/>.
/// </summary>
public sealed class LibretroGameBoyCore : IGameBoyCore
{
    private const int FramebufferByteCount = IGameBoyCore.ScreenWidth * IGameBoyCore.ScreenHeight * 3;

    private readonly string _coreLibraryPath;
    private readonly LibretroInstanceLease _lease;
    private readonly LibretroNative _native;
    private readonly byte[] _framebufferRgb24 = new byte[FramebufferByteCount];

    // Pinned callback delegates kept alive for the entire lifetime of the loaded native core.
    private readonly LibretroNative.RetroEnvironmentCallback _environmentCallback;
    private readonly LibretroNative.RetroVideoRefreshCallback _videoRefreshCallback;
    private readonly LibretroNative.RetroAudioSampleCallback _audioSampleCallback;
    private readonly LibretroNative.RetroAudioSampleBatchCallback _audioSampleBatchCallback;
    private readonly LibretroNative.RetroInputPollCallback _inputPollCallback;
    private readonly LibretroNative.RetroInputStateCallback _inputStateCallback;
    private readonly LibretroNative.RetroLogPrintfCallback _logPrintfCallback;
    private readonly IntPtr _logPrintfPtr;

    private IntPtr _directoryUtf8Ptr;
    private int _pixelFormat = LibretroNative.RetroPixelFormat0Rgb1555;
    private GameBoyButtons _buttons = GameBoyButtons.None;
    private bool _initialized;
    private bool _gameLoaded;
    private bool _disposed;

    /// <summary>
    /// Loads and initializes a native libretro Game Boy core from <paramref name="coreLibraryPath"/>.
    /// </summary>
    /// <param name="coreLibraryPath">Filesystem path to the native libretro shared library
    /// (for example <c>sameboy_libretro.dll</c> or <c>sameboy_libretro.so</c>).</param>
    public LibretroGameBoyCore(string coreLibraryPath)
    {
        _lease = LibretroInstanceLease.Acquire(coreLibraryPath);
        _coreLibraryPath = coreLibraryPath;

        try
        {
            if (string.IsNullOrWhiteSpace(coreLibraryPath) || !File.Exists(coreLibraryPath))
            {
                throw ErrorDiagnostic.Annotate(
                    new InvalidOperationException($"Libretro core library was not found at '{coreLibraryPath}'."),
                    ErrorCodes.GbCoreLoadFailed,
                    ("corePath", coreLibraryPath ?? string.Empty));
            }

            var fullPath = Path.GetFullPath(coreLibraryPath);
            var coreDirectory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
            _directoryUtf8Ptr = Marshal.StringToCoTaskMemUTF8(coreDirectory);

            _native = LibretroNative.Load(fullPath);

            _environmentCallback = OnEnvironment;
            _videoRefreshCallback = OnVideoRefresh;
            _audioSampleCallback = OnAudioSample;
            _audioSampleBatchCallback = OnAudioSampleBatch;
            _inputPollCallback = OnInputPoll;
            _inputStateCallback = OnInputState;
            _logPrintfCallback = OnLogPrintf;
            _logPrintfPtr = Marshal.GetFunctionPointerForDelegate(_logPrintfCallback);

            _native.SetEnvironment(_environmentCallback);
            _native.Init();
            _initialized = true;

            _native.SetVideoRefresh(_videoRefreshCallback);
            _native.SetAudioSample(_audioSampleCallback);
            _native.SetAudioSampleBatch(_audioSampleBatchCallback);
            _native.SetInputPoll(_inputPollCallback);
            _native.SetInputState(_inputStateCallback);
        }
        catch
        {
            CleanupNativeState();
            _lease.Dispose();
            throw;
        }
    }

    internal static string GetDefaultCoreFileName() =>
        OperatingSystem.IsWindows()
            ? "sameboy_libretro.dll"
            : OperatingSystem.IsMacOS()
                ? "sameboy_libretro.dylib"
                : "sameboy_libretro.so";

    /// <summary>
    /// Resolves the default native SameBoy libretro core path by checking an explicit override,
    /// <c>artifacts/emulators/sameboy/sameboy_libretro.{dll|so|dylib}</c>, and <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    /// <param name="overridePath">Optional explicit core library path override.</param>
    /// <param name="rootDirectory">Optional repository or workspace root directory to probe first.</param>
    /// <returns>The resolved path to the native core library.</returns>
    public static string ResolveDefaultCorePath(string? overridePath = null, string? rootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath);
        }

        var fileName = GetDefaultCoreFileName();

        var candidates = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            candidates.Add(Path.Combine(rootDirectory, "artifacts", "emulators", "sameboy", fileName));
        }

        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "emulators", "sameboy", fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "artifacts", "emulators", "sameboy", fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, fileName));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return Path.GetFullPath(candidates[0]);
    }

    /// <summary>Loads a Game Boy ROM image into the active libretro core.</summary>
    /// <param name="romBytes">Raw ROM image bytes.</param>
    public unsafe void LoadRom(ReadOnlySpan<byte> romBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (romBytes.IsEmpty)
        {
            throw ErrorDiagnostic.Annotate(
                new ArgumentException("ROM bytes must not be empty.", nameof(romBytes)),
                ErrorCodes.GbRomInvalid,
                ("corePath", _coreLibraryPath),
                ("romLength", 0));
        }

        if (_gameLoaded)
        {
            _native.UnloadGame();
            _gameLoaded = false;
        }

        Array.Clear(_framebufferRgb24);

        bool loaded;
        fixed (byte* romPtr = romBytes)
        {
            var info = new RetroGameInfo
            {
                Path = IntPtr.Zero,
                Data = (IntPtr)romPtr,
                Size = (nuint)romBytes.Length,
                Meta = IntPtr.Zero
            };
            loaded = _native.LoadGame(ref info);
        }

        if (!loaded)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Libretro core rejected the supplied Game Boy ROM ({romBytes.Length} bytes)."),
                ErrorCodes.GbRomInvalid,
                ("corePath", _coreLibraryPath),
                ("romLength", romBytes.Length));
        }

        _gameLoaded = true;
    }

    /// <summary>Sets the currently held joypad button state for subsequent frames.</summary>
    /// <param name="buttons">Bitmask of buttons to hold.</param>
    public void SetButtons(GameBoyButtons buttons)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _buttons = buttons;
    }

    /// <summary>Advances emulation by a single video frame.</summary>
    public void StepFrame()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_gameLoaded)
        {
            throw new InvalidOperationException("LoadRom must be called before stepping frames.");
        }

        _native.Run();
        GC.KeepAlive(this);
    }

    /// <summary>Returns a read-only view of the emulated system work RAM (WRAM).</summary>
    public unsafe ReadOnlySpan<byte> ReadWram()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_gameLoaded)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException("Cannot read WRAM before a ROM has been loaded."),
                ErrorCodes.GbMemoryReadFailed,
                ("corePath", _coreLibraryPath));
        }

        var ptr = _native.GetMemoryData(LibretroNative.RetroMemorySystemRam);
        var size = _native.GetMemorySize(LibretroNative.RetroMemorySystemRam);

        if (ptr == IntPtr.Zero || size == 0 || size > int.MaxValue)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    $"Libretro core returned invalid WRAM region (ptr=0x{ptr.ToInt64():X}, size={size})."),
                ErrorCodes.GbMemoryReadFailed,
                ("corePath", _coreLibraryPath),
                ("wramSize", (long)size));
        }

        return new ReadOnlySpan<byte>((void*)ptr, (int)size);
    }

    /// <summary>Copies the current 160x144 RGB24 framebuffer into <paramref name="destination"/>.</summary>
    /// <param name="destination">Target buffer of at least <c>ScreenWidth * ScreenHeight * 3</c> bytes.</param>
    public void CopyFramebufferRgb24(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (destination.Length < FramebufferByteCount)
        {
            throw new ArgumentException(
                $"Destination buffer must be at least {FramebufferByteCount} bytes, got {destination.Length}.",
                nameof(destination));
        }

        _framebufferRgb24.CopyTo(destination);
    }

    /// <summary>Serializes the current emulator state into a byte array.</summary>
    public unsafe byte[] SaveState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_gameLoaded)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException("Cannot save state before a ROM has been loaded."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "save"));
        }

        var size = _native.SerializeSize();
        if (size == 0 || size > (nuint)(int.MaxValue - FramebufferByteCount))
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Libretro core reported invalid save-state size ({size} bytes)."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "save"),
                ("stateSize", (long)size));
        }

        var nativeStateSize = (int)size;
        var buffer = new byte[nativeStateSize + FramebufferByteCount];
        bool ok;
        fixed (byte* ptr = buffer)
        {
            ok = _native.Serialize((IntPtr)ptr, size);
        }

        if (!ok)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Libretro core failed to serialize save state ({size} bytes)."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "save"),
                ("stateSize", (long)size));
        }

        _framebufferRgb24.CopyTo(buffer, nativeStateSize);
        return buffer;
    }

    /// <summary>Restores the emulator to a previously serialized state.</summary>
    /// <param name="state">Serialized state buffer produced by <see cref="SaveState"/>.</param>
    public unsafe void LoadState(ReadOnlySpan<byte> state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_gameLoaded || state.IsEmpty)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException(
                    "Cannot restore save state when no ROM is loaded or state buffer is empty."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "load"),
                ("stateLength", state.Length));
        }

        var nativeStateSize = _native.SerializeSize();
        if (nativeStateSize == 0 ||
            nativeStateSize > (nuint)(int.MaxValue - FramebufferByteCount) ||
            state.Length != (int)nativeStateSize + FramebufferByteCount)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Libretro save state has an invalid size ({state.Length} bytes)."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "load"),
                ("stateLength", state.Length),
                ("stateSize", (long)nativeStateSize));
        }

        bool ok;
        fixed (byte* ptr = state)
        {
            ok = _native.Unserialize((IntPtr)ptr, nativeStateSize);
        }

        if (!ok)
        {
            throw ErrorDiagnostic.Annotate(
                new InvalidOperationException($"Libretro core failed to restore save state ({state.Length} bytes)."),
                ErrorCodes.GbSaveStateFailed,
                ("corePath", _coreLibraryPath),
                ("operation", "load"),
                ("stateLength", state.Length));
        }

        state.Slice((int)nativeStateSize, FramebufferByteCount).CopyTo(_framebufferRgb24);
    }

    /// <summary>
    /// Unloads the active ROM, deinitializes the libretro core, frees the native library, and releases the
    /// instance guard.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            CleanupNativeState();
        }
        finally
        {
            _lease.Dispose();
        }
    }

    private void CleanupNativeState()
    {
        try
        {
            if (_gameLoaded && _native is not null)
            {
                _gameLoaded = false;
                _native.UnloadGame();
            }

            if (_initialized && _native is not null)
            {
                _initialized = false;
                _native.Deinit();
            }
        }
        finally
        {
            _native?.Dispose();

            if (_directoryUtf8Ptr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(_directoryUtf8Ptr);
                _directoryUtf8Ptr = IntPtr.Zero;
            }
        }
    }

    private bool OnEnvironment(uint cmd, IntPtr data)
    {
        switch (cmd)
        {
            case LibretroNative.RetroEnvironmentGetCanDupe:
                if (data == IntPtr.Zero)
                {
                    return false;
                }

                Marshal.WriteByte(data, 1);
                return true;

            case LibretroNative.RetroEnvironmentGetSystemDirectory:
            case LibretroNative.RetroEnvironmentGetSaveDirectory:
                if (data == IntPtr.Zero || _directoryUtf8Ptr == IntPtr.Zero)
                {
                    return false;
                }

                Marshal.WriteIntPtr(data, _directoryUtf8Ptr);
                return true;

            case LibretroNative.RetroEnvironmentSetPixelFormat:
                if (data == IntPtr.Zero)
                {
                    return false;
                }

                var format = Marshal.ReadInt32(data);
                if (format is LibretroNative.RetroPixelFormatXrgb8888 or LibretroNative.RetroPixelFormatRgb565)
                {
                    _pixelFormat = format;
                    return true;
                }

                return false;

            case LibretroNative.RetroEnvironmentGetLogInterface:
                if (data == IntPtr.Zero)
                {
                    return false;
                }

                Marshal.WriteIntPtr(data, _logPrintfPtr);
                return true;

            default:
                return false;
        }
    }

    private unsafe void OnVideoRefresh(IntPtr data, uint width, uint height, nuint pitch)
    {
        if (data == IntPtr.Zero || width != IGameBoyCore.ScreenWidth || height != IGameBoyCore.ScreenHeight)
        {
            return;
        }

        var w = (int)width;
        var h = (int)height;
        if (pitch > int.MaxValue)
        {
            return;
        }

        var pitchBytes = (int)pitch;

        if (_pixelFormat == LibretroNative.RetroPixelFormatXrgb8888)
        {
            if (pitchBytes < w * 4 || (long)(h - 1) * pitchBytes + w * 4 > int.MaxValue)
            {
                return;
            }

            var requiredBytes = (h - 1) * pitchBytes + w * 4;
            var src = new ReadOnlySpan<byte>((void*)data, requiredBytes);
            LibretroPixelConverter.ConvertXrgb8888ToRgb24(src, w, h, pitchBytes, _framebufferRgb24);
        }
        else if (_pixelFormat == LibretroNative.RetroPixelFormatRgb565)
        {
            if (pitchBytes < w * 2 || (long)(h - 1) * pitchBytes + w * 2 > int.MaxValue)
            {
                return;
            }

            var requiredBytes = (h - 1) * pitchBytes + w * 2;
            var src = new ReadOnlySpan<byte>((void*)data, requiredBytes);
            LibretroPixelConverter.ConvertRgb565ToRgb24(src, w, h, pitchBytes, _framebufferRgb24);
        }
    }

    private static void OnAudioSample(short left, short right)
    {
        // Headless training discards audio samples.
    }

    private static nuint OnAudioSampleBatch(IntPtr data, nuint frames) => frames;

    private static void OnInputPoll()
    {
        // Button state is pushed explicitly via SetButtons before StepFrame.
    }

    private short OnInputState(uint port, uint device, uint index, uint id)
    {
        if (port != 0 || device != LibretroNative.RetroDeviceJoypad || index != 0)
        {
            return 0;
        }

        var pressed = id switch
        {
            LibretroNative.RetroDeviceIdJoypadB => (_buttons & GameBoyButtons.B) != 0,
            LibretroNative.RetroDeviceIdJoypadSelect => (_buttons & GameBoyButtons.Select) != 0,
            LibretroNative.RetroDeviceIdJoypadStart => (_buttons & GameBoyButtons.Start) != 0,
            LibretroNative.RetroDeviceIdJoypadUp => (_buttons & GameBoyButtons.Up) != 0,
            LibretroNative.RetroDeviceIdJoypadDown => (_buttons & GameBoyButtons.Down) != 0,
            LibretroNative.RetroDeviceIdJoypadLeft => (_buttons & GameBoyButtons.Left) != 0,
            LibretroNative.RetroDeviceIdJoypadRight => (_buttons & GameBoyButtons.Right) != 0,
            LibretroNative.RetroDeviceIdJoypadA => (_buttons & GameBoyButtons.A) != 0,
            _ => false
        };

        return pressed ? (short)1 : (short)0;
    }

    private static void OnLogPrintf(int level, IntPtr fmt)
    {
        // No-op logger for headless execution.
    }
}
