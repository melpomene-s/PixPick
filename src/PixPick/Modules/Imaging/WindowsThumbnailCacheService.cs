using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace PixPick.Modules.Imaging;

public interface IWindowsThumbnailService
{
    BitmapSource? TryGetThumbnail(string filePath, int size);
}

public sealed class WindowsThumbnailCacheService : IWindowsThumbnailService
{
    private readonly IThumbnailCache? _thumbnailCache;

    public WindowsThumbnailCacheService()
    {
        try
        {
            var cacheType = Type.GetTypeFromCLSID(new Guid("50EF4544-AC9F-4A8E-B21B-8A26180DB13F"));
            _thumbnailCache = cacheType is null ? null : Activator.CreateInstance(cacheType) as IThumbnailCache;
        }
        catch
        {
            _thumbnailCache = null;
        }
    }

    public BitmapSource? TryGetThumbnail(string filePath, int size)
    {
        if (_thumbnailCache is null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var iidShellItem = typeof(IShellItem).GUID;
            var hr = SHCreateItemFromParsingName(filePath, IntPtr.Zero, ref iidShellItem, out var shellItem);
            if (hr < 0 || shellItem is null)
            {
                return null;
            }

            var flags = WTS_FLAGS.WTS_SCALETOREQUESTEDSIZE | WTS_FLAGS.WTS_FASTEXTRACT;
            hr = _thumbnailCache.GetThumbnail(
                shellItem,
                (uint)MathCompat.Clamp(size, 64, 1024),
                flags,
                out var sharedBitmap,
                out _,
                out _);

            if (hr < 0 || sharedBitmap is null)
            {
                return null;
            }

            hr = sharedBitmap.Detach(out var hBitmap);
            var ownsHandle = hr >= 0 && hBitmap != IntPtr.Zero;
            if (!ownsHandle)
            {
                hr = sharedBitmap.GetSharedBitmap(out hBitmap);
                if (hr < 0 || hBitmap == IntPtr.Zero)
                {
                    return null;
                }
            }

            try
            {
                var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                if (ownsHandle)
                {
                    DeleteObject(hBitmap);
                }

                if (shellItem is not null)
                {
                    Marshal.ReleaseComObject(shellItem);
                }
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr hObject);
}

[ComImport]
[Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
}

[ComImport]
[Guid("F676C15D-596A-4CE2-8234-33996F445DB1")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IThumbnailCache
{
    [PreserveSig]
    int GetThumbnail(
        [MarshalAs(UnmanagedType.Interface)] IShellItem pShellItem,
        uint cxyRequestedThumbSize,
        WTS_FLAGS flags,
        [MarshalAs(UnmanagedType.Interface)] out ISharedBitmap? ppvThumb,
        out WTS_CACHEFLAGS pOutFlags,
        out WTS_THUMBNAILID pThumbnailID);
}

[ComImport]
[Guid("091162A4-BC96-411F-AAE8-C5122CD03363")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISharedBitmap
{
    [PreserveSig]
    int GetSharedBitmap(out IntPtr phbm);

    [PreserveSig]
    int GetSize(out SIZE pSize);

    [PreserveSig]
    int GetFormat(out WTS_ALPHATYPE pat);

    [PreserveSig]
    int InitializeBitmap(IntPtr hbm, WTS_ALPHATYPE wtsAT);

    [PreserveSig]
    int Detach(out IntPtr phbm);
}

[StructLayout(LayoutKind.Sequential)]
internal struct SIZE
{
    public int cx;
    public int cy;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WTS_THUMBNAILID
{
    public Guid Value;
}

internal enum WTS_ALPHATYPE
{
    WTSAT_UNKNOWN = 0,
    WTSAT_RGB = 1,
    WTSAT_ARGB = 2
}

[Flags]
internal enum WTS_FLAGS : uint
{
    WTS_EXTRACT = 0x00000000,
    WTS_INCACHEONLY = 0x00000001,
    WTS_FASTEXTRACT = 0x00000002,
    WTS_FORCEEXTRACTION = 0x00000004,
    WTS_SLOWRECLAIM = 0x00000008,
    WTS_EXTRACTDONOTCACHE = 0x00000020,
    WTS_SCALETOREQUESTEDSIZE = 0x00000040,
    WTS_SKIPFASTEXTRACT = 0x00000080
}

[Flags]
internal enum WTS_CACHEFLAGS
{
    WTS_DEFAULT = 0x00000000,
    WTS_LOWQUALITY = 0x00000001,
    WTS_CACHED = 0x00000002
}


