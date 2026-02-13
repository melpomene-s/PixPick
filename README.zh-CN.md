# PixPick（.NET Framework 4.8）

[English README](README.md)

PixPick 是一个 *几乎完全使用 Vibe Coding 实现的* Windows 桌面小工具，用于本地照片和raw文件第一轮高速筛选。*不能保证稳定运行*。

## 核心功能
- 直接打开目录扫描，无需 Catalog 导入流程。
- 快速浏览与标记：
  - 方向键翻页。
  - `1-5` 评分，`P` 选中（默认 3 分），`X` 废片。
- 评分写回：
  - JPG 写入 EXIF/XMP 评分字段。
  - RAW 写入同名 XMP sidecar。
- 按最低星级导出，支持复制/移动。
- 进度条支持拖动跳转。
- UI 提供中英文切换按钮。
- 提供硬件加速开关，并显示实际生效状态（Render Tier + 渲染模式）。
- 直方图提供jpg和raw两种。

## 仓库结构
- `PixPick.sln`
- `src/PixPick/` 项目源码
- `THIRD_PARTY_LICENSES/libraw/` LibRaw 许可证
- `LICENSE` 项目 GPLv3 许可证声明

## 构建
命令：
```powershell
dotnet build PixPick.sln -c Release
```

输出：
- `src/PixPick/bin/Release/net48/PixPick.exe`

## 运行
```powershell
src/PixPick/bin/Release/net48/PixPick.exe
```

## 许可证
- 项目：GPLv3（见 `LICENSE`）
- LibRaw：见 `THIRD_PARTY_LICENSES/libraw/*`
