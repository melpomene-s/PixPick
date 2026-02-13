LibRaw runtime staging folder (no source modifications)

Runtime payload (Windows x64):
- bin/libraw.dll
- bin/libraw_raw_bridge.dll
- include/*.h (for native bridge build)
- licenses/* (original license files)

Current app behavior:
- RAW histogram uses LibRaw C API: libraw_init/open_file(or open_wfile)/unpack/recycle/close.
- No dcraw_emu path is used.
- RAW pixels are read from rawdata.raw_image via a tiny native bridge DLL.

No LibRaw source files were modified.
