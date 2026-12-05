# 清览 · Qinglan

面向 **Windows 11、Intel/AMD x64** 的本地图片查看器。采用轻盈简洁的相册界面，支持原比例瀑布流、方格图片墙、GIF/WebP 动图和图片格式关联。

当前版本：**0.7.0 测试版**。

[下载安装程序 (Setup)](https://github.com/MaxFantastic/qinglan/releases/download/v0.7.0/Qinglan-0.7.0-Win11-x64-Setup.exe) · [下载免安装便携版 (ZIP)](https://github.com/MaxFantastic/qinglan/releases/download/v0.7.0/Qinglan-0.7.0-Win11-x64.zip) · [查看更新日志](CHANGELOG.md) · [查看 Release](https://github.com/MaxFantastic/qinglan/releases/tag/v0.7.0) · [使用说明](docs/usage.md) · [源码说明](源码说明.md)

## 功能

- 原比例瀑布流与方格图片墙，支持多选批量操作（`Ctrl+A` / `Ctrl+点击` / `Shift+点击`）、调整缩略图大小、显示文件名、搜索、按名称/日期/大小升降序排序和按格式筛选。
- 子文件夹扫描、目录自动监听刷新、`.zip` / `.cbz` 图包直接浏览、路径收藏、单张及批量重命名/复制/移动/回收站；大图模式下删图、移图或重命名可直接原位更新，不闪回图库。
- 大图缩放（>=300% 锐利采样）、平移、顺/逆时针显示旋转、适应窗口、100% 查看、全屏自动隐藏工具栏、窗口置顶、滚轮切图/缩放切换、虚拟化底部缩略图条、透明图棋盘格与画布背景切换，及含 EXIF 的图片信息侧栏。
- 支持单窗口复用（NamedPipe）、另存为 / 格式转换（`Ctrl+Shift+S` 转 PNG/JPG/WebP/BMP）、复制图像画面（`Ctrl+Alt+C`）与粘贴直接看图（`Ctrl+V`，支持 `Ctrl+S` 另存为 PNG）。
- GIF、WebP 动图播放，支持暂停、逐帧、定位、倍速和有限/无限循环；最小化时暂停。
- 23 种图片扩展名的关联入口，可添加到 Windows“打开方式”，再进入系统默认应用页面完成选择。
- 浅色与深色外观（同步 Win11 深色标题栏），保留窗口位置尺寸、画布背景、布局、排序、缩略图大小等偏好。

双击外部或单张图片进入时优先直开大图，同时在后台异步补扫所在目录；图片墙优先准备视口附近的缩略图。进入大图时从已有缩略图展开，再补充清晰画面；前后切图不重复展开。静态大图按窗口准备，放大时按需细化，解码任务可取消。

## 下载与运行

1. 前往 [v0.7.0 Release](https://github.com/MaxFantastic/qinglan/releases/tag/v0.7.0) 下载安装程序 `Qinglan-0.7.0-Win11-x64-Setup.exe`（支持开始菜单/桌面快捷方式与卸载），或下载便携版 `Qinglan-0.7.0-Win11-x64.zip` 解压到固定文件夹直接双击 `Qinglan.exe`。
2. 包内已包含 .NET 桌面运行时、图像库、第三方许可、说明文档与生成的示例图片。
3. 打开图片文件夹，或将图片/文件夹/`.zip`/`.cbz` 图包拖入窗口。双击图片进入大图，`Esc` 返回图库。

如需把清览设为默认查看器，在左侧打开“图片格式关联”，勾选格式后点击“保存并设置默认…”，在 Windows 页面完成默认选择。移动或更换程序位置后，重新保存关联即可更新路径。

设置、收藏和缓存保存在当前 Windows 用户的 `%LOCALAPPDATA%\QinglanPrototype`，复制程序到其他电脑时各自保留本地数据。

## 图片格式与当前范围

格式入口包括 JPG/JPEG/JFIF、PNG、GIF、WebP、BMP、TIF/TIFF、ICO、HEIC/HEIF、AVIF、JXL、SVG、PSD，以及 DNG、CR2、CR3、NEF、ARW、ORF、RW2。

RAW 仍需更多真实相机样本验证；TIFF 等多页文件预览第一页，PSD 显示合成预览。当前不提供 APNG 动画、多页切页或局部像素修图（裁剪/调色）。

静态大图常规最长边最高 4096，超长竖图/横图按 12 MP 像素预算自适应放开至最高 16384；动图最长边最高 2048 并根据帧缓存预算缩小。100% 查看是观看比例，超大图仍受预览分辨率限制。更多画质、帧数和内存范围见[使用说明](docs/usage.md)。

## 从源码构建

需要 Windows 和 .NET 10 SDK。项目固定使用 `Magick.NET-Q8-x64 14.16.0`。

```powershell
git clone https://github.com/MaxFantastic/qinglan.git
cd qinglan
dotnet restore Qinglan.csproj
dotnet publish Qinglan.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
```

生成的程序为 `artifacts/publish/Qinglan.exe`。如需同时打包 **Inno Setup 6 安装程序**与便携 ZIP，可运行：

```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

产物位于 `artifacts/release/`（包含 `Qinglan-0.7.0-Win11-x64-Setup.exe`、`Qinglan-0.7.0-Win11-x64.zip` 与 `SHA256SUMS.txt`）。构建目录、本机状态与发布二进制已从 Git 跟踪中排除。

## 测试

程序自带格式解码、大图、缩略图调度、动图、文件管理、界面布局和格式关联的测试入口。运行方法、样本要求及测试范围见[测试说明](docs/testing.md)。

0.7.0 自测在 0.6.0 基础上新增多选与瀑布流列导航、单实例 NamedPipe、图包读取、长图解码、ICC 转换、格式导出与缩略图条布局检查后，共包含 **221 项通过**（其中 `--library-test` 1 项符号链接检查因无权限跳过；`--self-test` 因未随仓分发外部 `sample.heic` 触发 Magick 无 HEIC 编码委托限制除外）。完整变更见 [CHANGELOG.md](CHANGELOG.md)。

## 许可

本项目源代码尚未指定开源许可证。第三方组件遵循各自的许可，声明保留在 [third-party-licenses](third-party-licenses)。发布包中的静态与动图示例由本项目生成；外部兼容测试图片不随包分发。
