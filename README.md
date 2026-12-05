# 清览 · Qinglan

面向 **Windows 11、Intel/AMD x64** 的本地图片查看器。采用轻盈简洁的相册界面，支持原比例瀑布流、方格图片墙、GIF/WebP 动图和图片格式关联。

当前版本：**0.6.0 测试版**。

[查看更新日志](CHANGELOG.md) · [查看 Releases](https://github.com/MaxFantastic/qinglan/releases) · [使用说明](docs/usage.md) · [源码说明](源码说明.md)

## 功能

- 原比例瀑布流与方格图片墙，可调整缩略图大小、显示文件名、搜索、按名称/日期/大小升降序排序和按格式筛选。
- 子文件夹扫描、路径收藏、单张重命名、复制、移动及移到回收站；大图模式下删图、移图或重命名可直接原位更新，不闪回图库。
- 大图缩放、平移、顺/逆时针显示旋转、适应窗口、100% 查看、全屏自动隐藏工具栏、透明图棋盘格与画布背景切换，及含 EXIF 的图片信息侧栏。
- 复制图像画面（`Ctrl+Alt+C`）与粘贴直接看图（`Ctrl+V`，支持 `Ctrl+S` 另存为 PNG）。
- GIF、WebP 动图播放，支持暂停、逐帧、定位、倍速和有限/无限循环；最小化时暂停。
- 23 种图片扩展名的关联入口，可添加到 Windows“打开方式”，再进入系统默认应用页面完成选择。
- 浅色与深色外观（同步 Win11 深色标题栏），保留窗口位置尺寸、画布背景、布局、排序、缩略图大小等偏好。

双击外部或单张图片进入时优先直开大图，同时在后台异步补扫所在目录；图片墙优先准备视口附近的缩略图。进入大图时从已有缩略图展开，再补充清晰画面；前后切图不重复展开。静态大图按窗口准备，放大时按需细化，解码任务可取消。

## 下载与运行

1. 如需免安装运行包，可从 [Releases](https://github.com/MaxFantastic/qinglan/releases) 获取历史发布包，或按下方“从源码构建”自行编译 `0.6.0`。
2. 解压到固定文件夹，双击 `Qinglan.exe`。包内已包含 .NET 桌面运行时、图像库、许可文件和生成的示例图片。
3. 打开图片文件夹，或将图片/文件夹拖入窗口。双击图片进入大图，`Esc` 返回图库。

如需把清览设为默认查看器，在左侧打开“图片格式关联”，勾选格式后点击“保存并设置默认…”，在 Windows 页面完成默认选择。移动或更换程序位置后，重新保存关联即可更新路径。

设置、收藏和缓存保存在当前 Windows 用户的 `%LOCALAPPDATA%\QinglanPrototype`，复制程序到其他电脑时各自保留本地数据。

## 图片格式与当前范围

格式入口包括 JPG/JPEG/JFIF、PNG、GIF、WebP、BMP、TIF/TIFF、ICO、HEIC/HEIF、AVIF、JXL、SVG、PSD，以及 DNG、CR2、CR3、NEF、ARW、ORF、RW2。

RAW 仍需更多真实相机样本验证；TIFF 等多页文件预览第一页，PSD 显示合成预览。当前不提供 APNG 动画、批量操作、图片编辑、格式转换或自动目录监视。

静态大图预览最长边最高 4096，动图最长边最高 2048 并根据帧缓存预算缩小。100% 查看是观看比例，超大图仍受预览分辨率限制。更多画质、帧数和内存范围见[使用说明](docs/usage.md)。

## 从源码构建

需要 Windows 和 .NET 10 SDK。项目固定使用 `Magick.NET-Q8-x64 14.16.0`。

```powershell
git clone https://github.com/MaxFantastic/qinglan.git
cd qinglan
dotnet restore Qinglan.csproj
dotnet publish Qinglan.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
```

生成的程序为 `artifacts/publish/Qinglan.exe`。构建目录、本机状态与发布二进制已从 Git 跟踪中排除。

## 测试

程序自带格式解码、大图、缩略图调度、动图、文件管理、界面布局和格式关联的测试入口。运行方法、样本要求及测试范围见[测试说明](docs/testing.md)。

0.6.0 自测新增窗口记忆、逆时针旋转、画布背景、原位索引、EXIF 读取与透明检测检查后，共包含 **210 项通过**（其中 `--library-test` 1 项符号链接检查因无权限跳过；`--self-test` 因未随仓分发外部 `sample.heic` 触发 Magick 无 HEIC 编码委托限制除外）。完整变更见 [CHANGELOG.md](CHANGELOG.md)。

## 许可

本项目源代码尚未指定开源许可证。第三方组件遵循各自的许可，声明保留在 [third-party-licenses](third-party-licenses)。发布包中的静态与动图示例由本项目生成；外部兼容测试图片不随包分发。
