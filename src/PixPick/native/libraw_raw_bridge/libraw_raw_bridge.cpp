#include <cstddef>
#include <cstdint>
#include <limits>
#include "libraw/libraw.h"

#if defined(_WIN32)
#define LIBRAW_BRIDGE_EXPORT extern "C" __declspec(dllexport)
#else
#define LIBRAW_BRIDGE_EXPORT extern "C"
#endif

LIBRAW_BRIDGE_EXPORT const unsigned short* libraw_bridge_get_raw_image_ptr(libraw_data_t* lr)
{
    if (lr == nullptr)
    {
        return nullptr;
    }

    return lr->rawdata.raw_image;
}

LIBRAW_BRIDGE_EXPORT int libraw_bridge_get_raw_image_count(libraw_data_t* lr)
{
    if (lr == nullptr || lr->rawdata.raw_image == nullptr)
    {
        return 0;
    }

    const auto width = static_cast<size_t>(lr->sizes.raw_width);
    const auto height = static_cast<size_t>(lr->sizes.raw_height);
    if (width == 0 || height == 0)
    {
        return 0;
    }

    const auto count = width * height;
    if (count > static_cast<size_t>(std::numeric_limits<int>::max()))
    {
        return 0;
    }

    return static_cast<int>(count);
}

LIBRAW_BRIDGE_EXPORT int libraw_bridge_get_raw_dimensions(libraw_data_t* lr, int* width, int* height)
{
    if (lr == nullptr || width == nullptr || height == nullptr)
    {
        return -1;
    }

    *width = static_cast<int>(lr->sizes.raw_width);
    *height = static_cast<int>(lr->sizes.raw_height);
    return 0;
}
