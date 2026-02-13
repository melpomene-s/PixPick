using System.Windows.Media.Imaging;

namespace PixPick.Modules.Pipeline;

internal sealed class CachedImageItem
{
    public BitmapSource? Low { get; set; }
    public BitmapSource? High { get; set; }
    public bool IoReady { get; set; }
    public DateTime LastTouchUtc { get; set; } = DateTime.UtcNow;
}

