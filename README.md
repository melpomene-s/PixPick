# PixPick (.NET Framework 4.8)

[中文说明](README.zh-CN.md)

PixPick is a Windows desktop utility *built almost entirely via Vibe Coding* for high-speed first-pass local photo and RAW culling. *Stable operation is not guaranteed.*

## Key Features
- Open folder and scan directly, no catalog import.
- Fast navigation and marking:
  - Arrow keys for navigation.
  - `1-5` rating, `P` pick (default 3 stars), `X` reject.
- Rating writeback:
  - JPG writes EXIF/XMP rating fields.
  - RAW writes to same-name XMP sidecar.
- Export by minimum rating with copy/move mode.
- Progress slider supports drag-to-jump.
- UI provides a Chinese/English language toggle.
- Hardware acceleration toggle with effective status display (Render Tier + render mode).
- Histogram supports both JPG and RAW.

## Repository Layout
- `PixPick.sln`
- `src/PixPick/` source project
- `THIRD_PARTY_LICENSES/libraw/` LibRaw license files
- `LICENSE` GPLv3 project license declaration

## Build
Command:
```powershell
dotnet build PixPick.sln -c Release
```

Output:
- `src/PixPick/bin/Release/net48/PixPick.exe`

## Run
```powershell
src/PixPick/bin/Release/net48/PixPick.exe
```

## License
- Project: GPLv3 (`LICENSE`)
- LibRaw: see `THIRD_PARTY_LICENSES/libraw/*`
