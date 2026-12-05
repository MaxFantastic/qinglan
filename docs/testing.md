# 测试说明

以下入口运行已发布的 Windows 单文件程序。每一组使用独立目录，测试报告为 JSON。

| 入口 | 范围 |
| --- | --- |
| `--thumbnail-test <目录>` | EXIF 方向、透明度、磁盘缓存、取消、工作进程与视口任务调度 |
| `--preview-test <目录>` | 静态大图、缓存、取消、分辨率升级和观看位置保持 |
| `--animation-test <目录>` | GIF/WebP 合成、透明度、帧时长、循环、暂停、定位及预算 |
| `--self-test <目录>` | 格式样本与图片墙逻辑 |
| `--layout-test <目录>` | 内存中构造和测量图库、侧栏与大图控件布局 |
| `--presentation-test <目录>` | 格式筛选、排序、返回定位、设置兼容和缩放 |
| `--library-test <目录>` | 目录扫描、收藏、复制、移动、重命名和回收站 |
| `--association-test <目录>` | 格式关联注册、路径引用、更新、回滚与默认选择保留 |
| `--animation-compat <样本目录> <报告目录>` | 外部 GIF/WebP 动图兼容检查 |

## PowerShell 示例

WinExe 从 PowerShell 启动时，应等待子进程结束并检查退出码：

```powershell
$exe = Join-Path $PWD 'artifacts/publish/Qinglan.exe'
$qa = Join-Path $PWD 'artifacts/qa/association'
$process = Start-Process -FilePath $exe -ArgumentList @('--association-test', ('"' + $qa + '"')) -WindowStyle Hidden -Wait -PassThru
$process.ExitCode
```

格式关联测试只写入 `HKCU\Software\QinglanPrototype\AssociationTests\<GUID>` 下的隔离子树，结束后清理，不改变真实图片扩展名的候选列表或用户默认选择。

文件管理测试会在所选目录中创建专用样本；回收站检查会回收并恢复它自己创建的小文件。创建目录符号链接需要相应权限，缺少权限时该项记录 `skipped`。布局测量不能替代实际桌面交互和不同 DPI 设备的检查。

## 样本

可通过以下入口生成本项目的演示图：

```text
Qinglan.exe --make-samples <示例目录>
Qinglan.exe --make-animation-samples <动图目录>
Qinglan.exe --make-memory-samples <大图目录>
```

完整 HEIC 自测需要将 libheif 的 `examples/example.heic` 放入测试目录，命名为 `sample.heic`。额外兼容检查使用 Google 的 100 帧 WebP 与 WPT 的 2 帧 GIF；这些外部图片不存入本仓库或发布包。

`QINGLAN_DATA_DIR` 可将设置和缓存隔离到测试目录，应在进程首次访问 `AppPaths` 之前设置。

## 性能检查

```text
Qinglan.exe --benchmark-thumbnails <图片目录> <报告目录>
Qinglan.exe --benchmark-preview <图片目录> <报告目录>
Qinglan.exe --memory-test <生成的大图目录> <报告目录>
```

性能入口读取源图，生成独立缓存和报告。进程组内存采样时应独立运行，避免同路径的另一个窗口或测试进程混入结果。结果包含运行时及解码临时资源，缓存预算不等于程序总内存上限。

## 0.7.0 验证记录

2026-12-05 的发布版单文件自测通过数如下（另 1 项目录符号链接检查因无创建权限跳过；`--self-test` 中其余 16 项通过，`heic` 样本因未提供外部 `sample.heic` 触发 Magick 无 HEIC 编码委托限制）：

| 检查组 | 通过 |
| --- | ---: |
| 缩略图与调度（`--thumbnail-test`） | 28 |
| 静态大图、长图、ICC 与导出（`--preview-test`） | 35 |
| 动图（`--animation-test`） | 31 |
| 界面布局含缩略图条（`--layout-test`） | 19 |
| 筛选、窗口、单实例、多选与 EXIF（`--presentation-test`） | 34 |
| 文件管理与 ZIP/CBZ 图包（`--library-test`） | 22 |
| 图片格式关联（`--association-test`） | 36 |
| 格式与图片墙基础（`--self-test`，不含无编码器样本） | 16 |
| 合计 | 221 |

## 0.6.0 验证记录

2026-12-05 的发布版单文件自测通过数如下（另 1 项目录符号链接检查因无创建权限跳过；`--self-test` 中其余 16 项通过，`heic` 样本因未提供外部 `sample.heic` 触发 Magick 无 HEIC 编码委托限制）：

| 检查组 | 通过 |
| --- | ---: |
| 缩略图与调度（`--thumbnail-test`） | 28 |
| 静态大图与透明检测（`--preview-test`） | 31 |
| 动图（`--animation-test`） | 31 |
| 界面布局（`--layout-test`） | 17 |
| 筛选、排序、窗口与 EXIF（`--presentation-test`） | 31 |
| 文件管理（`--library-test`） | 20 |
| 图片格式关联（`--association-test`） | 36 |
| 格式与图片墙基础（`--self-test`，不含无编码器样本） | 16 |
| 合计 | 210 |

## 0.5.1 交付记录

2026-11-03 交付版本的自动检查通过数如下：

| 检查组 | 通过 |
| --- | ---: |
| 缩略图与调度 | 28 |
| 静态大图 | 28 |
| 动图 | 31 |
| 外部动图兼容 | 2 |
| 格式与图片墙 | 17 |
| 界面布局 | 17 |
| 筛选、排序与观看行为 | 23 |
| 文件管理 | 20 |
| 图片格式关联 | 36 |
| 合计 | 202 |

另 1 项目录链接检查因权限跳过。注册表的写入与回滚使用隔离测试子树验证；桌面验收覆盖关联窗口的勾选、计数、滚动、深浅色和关闭行为。真实 Windows 默认应用选择留给使用者完成。
