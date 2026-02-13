using System.IO;
using System.Runtime.InteropServices;
using PixPick.Modules.Histogram;

namespace PixPick.Modules.Imaging;

public sealed class LibRawApiHistogramSource : IRawHistogramSource
{
    private readonly string[] _libRawDllCandidates;
    private readonly string[] _bridgeDllCandidates;
    private readonly object _nativeLoadLock = new();
    private bool _nativeLoadAttempted;
    private nint _libRawHandle;
    private nint _bridgeHandle;

    public LibRawApiHistogramSource(string? libRawDllPath = null, string? bridgeDllPath = null)
    {
        _libRawDllCandidates =
        [
            libRawDllPath ?? string.Empty,
            Path.Combine(AppContext.BaseDirectory, "libraw.dll"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "third_party_runtime", "libraw", "bin", "libraw.dll"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "third_party_runtime", "libraw", "bin", "libraw.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "PixPick", "third_party_runtime", "libraw", "bin", "libraw.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "ImageViewerMvp", "third_party_runtime", "libraw", "bin", "libraw.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "third_party_runtime", "libraw", "bin", "libraw.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "LibRaw-0.22.0", "buildfiles", "release-x86_64", "libraw.dll")
        ];

        _bridgeDllCandidates =
        [
            bridgeDllPath ?? string.Empty,
            Path.Combine(AppContext.BaseDirectory, "libraw_raw_bridge.dll"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "third_party_runtime", "libraw", "bin", "libraw_raw_bridge.dll"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "third_party_runtime", "libraw", "bin", "libraw_raw_bridge.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "PixPick", "third_party_runtime", "libraw", "bin", "libraw_raw_bridge.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "ImageViewerMvp", "third_party_runtime", "libraw", "bin", "libraw_raw_bridge.dll"),
            Path.Combine(Directory.GetCurrentDirectory(), "third_party_runtime", "libraw", "bin", "libraw_raw_bridge.dll")
        ];
    }

    public Task<HistogramData?> TryGetRawHistogramAsync(string rawPath, CancellationToken cancellationToken)
    {
        return Task.Run(() => TryComputeRawHistogram(rawPath, cancellationToken), cancellationToken);
    }

    private HistogramData? TryComputeRawHistogram(string rawPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(rawPath))
        {
            return null;
        }

        if (!EnsureNativeLibrariesLoaded())
        {
            return null;
        }

        IntPtr ctx = IntPtr.Zero;
        try
        {
            ctx = LibRawNative.libraw_init(0);
            if (ctx == IntPtr.Zero)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var openCode = OpenFile(ctx, rawPath);
            if (openCode != 0)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var unpackCode = LibRawNative.libraw_unpack(ctx);
            if (unpackCode != 0)
            {
                return null;
            }

            if (!TryGetRawImagePointer(ctx, out var rawImagePtr, out var pixelCount))
            {
                return null;
            }

            var maxValue = LibRawNative.libraw_get_color_maximum(ctx);
            return BuildLumaHistogramFromRawImage(rawImagePtr, pixelCount, maxValue);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ctx != IntPtr.Zero)
            {
                try { LibRawNative.libraw_recycle(ctx); } catch { }
                try { LibRawNative.libraw_close(ctx); } catch { }
            }
        }
    }

    private static int OpenFile(IntPtr ctx, string rawPath)
    {
        var openWideResult = LibRawNative.libraw_open_wfile(ctx, rawPath);
        if (openWideResult == 0)
        {
            return 0;
        }

        return LibRawNative.libraw_open_file(ctx, rawPath);
    }

    private static bool TryGetRawImagePointer(IntPtr libRawContext, out IntPtr rawImagePtr, out int pixelCount)
    {
        rawImagePtr = LibRawBridgeNative.libraw_bridge_get_raw_image_ptr(libRawContext);
        pixelCount = LibRawBridgeNative.libraw_bridge_get_raw_image_count(libRawContext);

        if (rawImagePtr == IntPtr.Zero || pixelCount <= 0)
        {
            return false;
        }

        return true;
    }

    private static unsafe HistogramData BuildLumaHistogramFromRawImage(IntPtr rawImagePtr, int pixelCount, int maxValueFromLibRaw)
    {
        var histogram = new HistogramData();
        var maxValue = maxValueFromLibRaw > 0 ? maxValueFromLibRaw : ushort.MaxValue;
        var samples = (ushort*)rawImagePtr.ToPointer();

        for (var i = 0; i < pixelCount; i++)
        {
            var value = samples[i];
            var bin = (int)((uint)value * 255u / (uint)maxValue);
            histogram.Luma[MathCompat.Clamp(bin, 0, 255)]++;
        }

        histogram.NormalizeInPlace();
        return histogram;
    }

    private bool EnsureNativeLibrariesLoaded()
    {
        lock (_nativeLoadLock)
        {
            if (_libRawHandle != 0 && _bridgeHandle != 0)
            {
                return true;
            }

            if (_nativeLoadAttempted)
            {
                return false;
            }

            _nativeLoadAttempted = true;
            var libRawPath = _libRawDllCandidates.FirstOrDefault(File.Exists);
            var bridgePath = _bridgeDllCandidates.FirstOrDefault(File.Exists);
            if (string.IsNullOrWhiteSpace(libRawPath) || string.IsNullOrWhiteSpace(bridgePath))
            {
                return false;
            }

            var runtimeLibRaw = Path.Combine(AppContext.BaseDirectory, "libraw.dll");
            var runtimeBridge = Path.Combine(AppContext.BaseDirectory, "libraw_raw_bridge.dll");

            TryCopy(libRawPath, runtimeLibRaw);
            TryCopy(bridgePath, runtimeBridge);

            var libRawLoaded = TryLoadLibrary(runtimeLibRaw, out _libRawHandle) ||
                               TryLoadLibrary(libRawPath, out _libRawHandle) ||
                               TryLoadLibrary("libraw.dll", out _libRawHandle);
            if (!libRawLoaded)
            {
                return false;
            }

            var bridgeLoaded = TryLoadLibrary(runtimeBridge, out _bridgeHandle) ||
                               TryLoadLibrary(bridgePath, out _bridgeHandle) ||
                               TryLoadLibrary("libraw_raw_bridge.dll", out _bridgeHandle);
            if (!bridgeLoaded)
            {
                FreeLibrary(_libRawHandle);
                _libRawHandle = 0;
                return false;
            }

            return true;
        }
    }

    private static bool TryLoadLibrary(string path, out nint handle)
    {
        handle = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        handle = Kernel32.LoadLibrary(path);
        return handle != 0;
    }

    private static void FreeLibrary(nint handle)
    {
        if (handle != 0)
        {
            Kernel32.FreeLibrary(handle);
        }
    }

    private static void TryCopy(string source, string target)
    {
        try
        {
            if (!File.Exists(target) ||
                !string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, target, true);
            }
        }
        catch
        {
            // If copy fails, fallback to direct load from source path.
        }
    }

    private static class LibRawNative
    {
        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libraw_init(uint flags);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern int libraw_open_file(IntPtr lr, string fileName);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        public static extern int libraw_open_wfile(IntPtr lr, string fileName);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libraw_unpack(IntPtr lr);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_recycle(IntPtr lr);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_close(IntPtr lr);

        [DllImport("libraw.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libraw_get_color_maximum(IntPtr lr);
    }

    private static class LibRawBridgeNative
    {
        [DllImport("libraw_raw_bridge.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libraw_bridge_get_raw_image_ptr(IntPtr lr);

        [DllImport("libraw_raw_bridge.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libraw_bridge_get_raw_image_count(IntPtr lr);
    }

    private static class Kernel32
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool FreeLibrary(nint hModule);
    }
}


