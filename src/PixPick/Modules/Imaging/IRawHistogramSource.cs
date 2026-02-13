using PixPick.Modules.Histogram;

namespace PixPick.Modules.Imaging;

public interface IRawHistogramSource
{
    Task<HistogramData?> TryGetRawHistogramAsync(string rawPath, CancellationToken cancellationToken);
}

