# VideoCompact 5.0

[中文](README.md) · [MIT](LICENSE)

VideoCompact is a Windows batch video compression tool for NVIDIA NVENC. It compares AV1 and HEVC samples against quality and size targets. It keeps originals and writes verified copies to a separate directory.

## Setup

Install .NET 8 Desktop Runtime and a compatible NVIDIA driver. Place ffmpeg.exe, ffprobe.exe and ffplay.exe beside the application or set VIDEOCOMPACT_FFMPEG_DIR to their directory. Use a build with NVENC, libvmaf, CAMBI and XPSNR. External components have separate licenses.

For development install the .NET 8 SDK, then run these commands on Windows.

```powershell
dotnet publish VideoCompact.csproj -c Release -o publish
dotnet publish/VideoCompact.dll --self-test
```

## First run

Select separate input and output folders. Scan with 扫描列表, select a few items and run 仅试压 to test settings. 生成合格副本 creates copies. Filters can hide checked rows. Review the count before starting. The UI is in Chinese.

Use 校验副本 before manually replacing files. This checks both files against their recorded SHA-256 digests, checks stream properties and chapter timing, and decodes the copy. Older copies without a baseline require manual review. Quality sampling cannot guarantee every frame is identical. Keep a backup.

The app stores path information locally. Do not include settings, databases, unredacted logs, reports, videos or private screenshots in issues.
