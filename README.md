# webptool-c

用 C# / WPF 写的一个图形化外壳，调用 libwebp 的命令行工具，把图片序列或 GIF 转成 WebP。

![界面截图](https://raw.githubusercontent.com/shixingxing/webptool-c/master/test_img/demo.png)

## 功能

- **图片序列 → 动图 WebP**：多选或拖入一批图片，按文件名自然排序后合成（`img2webp`）
- **GIF → WebP**：`gif2webp`，默认沿用原文件名
- **预览 WebP**：调用 `vwebp` 打开查看器
- 参数：帧率（自动换算每帧毫秒）、压缩质量 0~100、循环次数（0=无限）、无损压缩开关
- 输出目录、输出文件名可指定；留空则输出到第一张图片所在目录
- 列表带缩略图、序号、文件大小；支持把文件/文件夹直接拖进窗口
- 列表支持**拖拽排序**（拖到列表上下边缘会自动滚动）、右键「移除选中（Del）」「上移 / 下移」「按文件名重新排序」；手动调过顺序后，新追加的图片只往后排，不再按文件名重排
- 生成前检查所有帧尺寸是否一致，不一致直接指出是哪一帧
- 转换期间界面不卡死：按钮与参数锁定 + 进度条 + 状态栏显示已用时；可随时点**「取消」**终止工具进程；10 分钟超时自动终止；关窗前会确认
- 失败时回显工具的错误输出（比如 <code>Frame #1 dimension mismatched</code>）

## 目录结构

```
webptool/             WPF 项目（源码）
webptool.tests/       单元测试（xunit，锁住命令行拼接与帧尺寸预检）
tools/                libwebp 1.6.0 命令行工具（img2webp / gif2webp / vwebp 等）+ freeglut.dll
test_img/             示例图片
release/              发布产物（不入库，由 publish.ps1 生成）
publish.ps1           一键发布脚本
```

## 构建

需要 .NET 10 SDK（目标框架 `net10.0-windows`，LTS 支持至 2028-11）。

```powershell
# 开发调试：构建后 tools\*.exe 会自动复制到输出目录
dotnet build webptool/webptool.csproj

# 跑单元测试
dotnet test webptool.tests/webptool.tests.csproj

# 生成发布包到 release/
pwsh -File publish.ps1
# 若提示 "running scripts is disabled"（默认执行策略 Restricted），用这条：
# powershell -ExecutionPolicy Bypass -File publish.ps1
```

开发时用 Visual Studio 打开 `webptool.sln` 直接 F5 也行，`tools/` 里的 exe 会随构建自动复制过去。

## 持续集成

`.github/workflows/build.yml`：push / PR 到 master 时跑「构建 + 单元测试」；只有测试通过、并且打 `v*` tag 时才会 `publish.ps1` 出包并上传 artifact。

## 运行

发布包里的 `webptool.exe` 需要 **.NET 10 桌面运行时**（Windows Desktop Runtime）。系统没有时 Windows 会提示下载安装；
或者用 `pwsh -File publish.ps1 -SelfContained` 打一个自带运行时的版本。

`webptool.exe` 必须和 `img2webp.exe`、`gif2webp.exe`、`vwebp.exe`、`freeglut.dll` 放在同一目录
（`publish.ps1` 会自动放好）。`freeglut.dll` 只被 `vwebp.exe`（预览功能）用到，缺了它预览会静默失效。

工具版本：libwebp **1.6.0**（官方 `libwebp-1.6.0-windows-x64.zip`，x64，静态 CRT，
无 VC++ 运行库依赖）。
