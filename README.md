# VideoCompact 4.0.3

Windows 批量视频压缩助手。使用 NVIDIA NVENC 在 AV1 和 HEVC 之间试压择优，保留原片，在独立目录生成通过检查的副本。

## 构建与运行

1. 在 Windows 上安装 .NET 8 SDK 和支持 NVENC 的 NVIDIA 驱动。
2. 在仓库根目录运行以下 PowerShell 命令。

    dotnet publish VideoCompact.csproj -c Release -o publish

3. 将 ffmpeg.exe、ffprobe.exe 和 ffplay.exe 放入 publish，或将环境变量 VIDEOCOMPACT_FFMPEG_DIR 指向包含这三个文件的绝对目录。FFmpeg 需要支持所用的 NVENC 编码器、libvmaf、CAMBI 和 XPSNR。
4. 运行 publish 中的 VideoCompact.exe。点击「检测显卡」，确认编码支持情况。没有可用的 libvmaf_cuda 时会使用 CPU 评分。

## 使用

- 首次运行选择两个互不包含的目录。扫描显示全部支持的视频，默认预选体积最大的 10 个，设为 0 可全选。筛选可能保留隐藏项的勾选。
- 先用少量文件「仅试压」，确认画质和预计节省，再点「生成合格副本」。成品会完整解码并抽检画质。抽检不能代替人工确认。
- 副本保留相对目录和文件名，默认跟随原封装。封装变化时扩展名也会变化。遇到同名文件不会覆盖。保留原片时需要为副本另备空间。

## 本地数据

程序会在本地保存设置、任务队列和历史记录。设置、日志、报表、断点文件和数据库可能包含完整路径。请将视频、缓存和副本目录放在仓库之外。仓库仅收录源代码、构建配置与说明，新增文件需明确加入允许列表。

提交问题时，请先从截图和日志中移除用户名、文件名、目录和其他个人信息。

## 开源许可

VideoCompact 的源代码采用 [MIT 许可证](LICENSE)。FFmpeg、NVIDIA 驱动及其他外部组件需另行安装，各自遵循其原有许可。
