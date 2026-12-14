# tools/ 依赖盘点与 libwebp 源码化改造评估

> 基线：`cdda5fe`。实测环境：Windows 10 22H2 / .NET SDK 11.0.101。
> 目标仓库：https://chromium.googlesource.com/webm/libwebp （镜像 `github.com/webmproject/libwebp`）

---

## 0. 结论先行

| 判定项 | 结论 |
|---|---|
| 当前依赖来源 | ❌ **不可确认**。版本可测（1.1.0），但无版本资源、无数字签名、无 LICENSE、无任何来源记录；且 11 个 exe 呈现 **3 种不同的 CRT/链接配置**，不像同一套可复现构建的产物 |
| 引用方式 | ✅ 极简：`Process.Start` 拉起子进程，**唯一耦合点是 `ToolPath()` + 3 个硬编码 exe 名**。C# 侧对 libwebp 的 API 零依赖 |
| 实测发现的问题 | 🔴 `vwebp.exe` 缺 `freeglut.dll`，**实测退出码 0xC0000135**，「预览 WebP」功能静默失效<br>🔴 libwebp **1.1.0 含 CVE-2023-4863**（解码堆溢出，在野利用，CVSS 8.8）<br>🟠 `img2webp.exe` 依赖 VC++ Redist，干净机器会挂；`gif2webp.exe` 反而不依赖 |
| 源码化工作量 | 形态 A（保留 CLI，源码构建）：**2–3.5 人日**，C# 改动 ≈ 0<br>形态 B（P/Invoke 去掉子进程）：8–12 人日，`WebpArgs` 与 12 个单测作废 |
| 建议 | **两步走**：先换 1.6.0 官方预编译止血（0.5 小时），再上源码构建（可审计、可裁剪、可打补丁）。同时**干掉 vwebp**，它是唯一带着 CVE 暴露面 + 缺失 DLL + 静态链接冲突的组件 |

---

## 1. tools/ 现状

### 1.1 清单（11 个 exe，共 4.7 MB，全部 x64 PE）

| 文件 | 体积 | 代码是否引用 | 导入的非系统 DLL | 说明 |
|---|---:|---|---|---|
| `img2webp.exe` | 526 KB | ✅ **核心** | `VCRUNTIME140.dll` + UCRT | 图片序列 → 动图 WebP |
| `gif2webp.exe` | 784 KB | ✅ **核心** | 无（仅 `msvcrt.dll`） | GIF → WebP |
| `vwebp.exe` | 480 KB | ✅ 预览 | **`freeglut.dll`（未随包！）** + `OPENGL32.dll` | 已实测无法启动 |
| `cwebp.exe` | 520 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | 单图转 WebP |
| `dwebp.exe` | 289 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | WebP 转图片 |
| `webpmux.exe` | 57 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | 容器操作 |
| `webpinfo.exe` | 45 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | 容器信息 |
| `webp_quality.exe` | 49 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | extras 质量评估 |
| `get_disto.exe` | 505 KB | ❌ 未用 | `VCRUNTIME140.dll` + UCRT | PSNR/SSIM 对比 |
| `anim_diff.exe` | 762 KB | ❌ 未用 | 无（仅 `msvcrt.dll`） | 动画差异 |
| `anim_dump.exe` | 866 KB | ❌ 未用 | 无（仅 `msvcrt.dll`） | 动画拆帧 |

实测版本：**全部为 libwebp 1.1.0**（2021-01 发布，最新为 1.6.0 / 2025-06-30）。

### 1.2 引用方式（唯一耦合点）

```
webptool/MainWindow.Convert.cs
├── ToolPath(exeName)          → BaseDirectory 或 BaseDirectory\tools 下找 exe
├── RunToolAsync(...)          → Process.Start + 重定向 stdout/stderr + 10 分钟超时
└── LaunchTool(...)            → 预览用，不等待退出
```

硬编码的 exe 名只有 3 个：

| 位置 | 调用 |
|---|---|
| `MainWindow.Convert.cs:259` | `RunConvertAsync("img2webp.exe", ...)` |
| `MainWindow.Convert.cs:312` | `RunConvertAsync("gif2webp.exe", ...)` |
| `MainWindow.Convert.cs:409` | `LaunchTool("vwebp.exe", ...)` |

**关键结论：C# 侧不 link libwebp，不 P/Invoke，不解析 WebP 格式**（`FrameSizeCheck` 用 WPF 解码，`WebpArgs` 只拼命令行）。这意味着"把二进制换成源码构建的二进制"对 C# 代码几乎无影响——这是本次改造最大的有利条件。

### 1.3 打包链路

```
tools\*.exe
  → webptool.csproj  <None Include="..\tools\*.exe" CopyToOutputDirectory="PreserveNewest" ExcludeFromSingleFile="true">
  → publish.ps1      Copy-Item (Join-Path $tools '*.exe') $out -Force
  → CI               upload-artifact webptool-win-x64 ← release/**
```

三个环节**都是全量 `*.exe` 通配**，没有白名单、没有存在性断言、没有版本断言。所以：往 `tools/` 里多放一个 exe 就会被打进发布包，少一个也不会有任何构建期报错（运行时才炸）。

### 1.4 溯源结论

| 检查项 | 结果 |
|---|---|
| 版本资源（VERSIONINFO） | ❌ 11 个 exe 全部为空 |
| 数字签名 | ❌ 全部 `NotSigned` |
| 仓库内来源记录 | ❌ 无（README 只写"libwebp 命令行工具"） |
| 仓库内 LICENSE | ❌ **整个仓库没有任何许可文件**（libwebp 是 BSD-3-Clause，再分发需附版权声明） |
| CRT 配置 | ⚠️ **三种并存**：`VCRUNTIME140`+UCRT（7 个）/ 仅 `msvcrt`（3 个）/ 依赖 `freeglut`（1 个） |

CRT 三种并存说明这些二进制**不是同一次构建、同一套工具链**产出的，无法排除其中混入了更早或来源不同的版本。对于一个会解析用户提供文件的组件，这是审计上的硬伤。

---

## 2. 实测发现的三个问题

### 🔴 P0-1：`vwebp.exe` 缺 `freeglut.dll`，预览功能静默失效

```
vwebp.exe -version  →  exit = 3221225781 (0xC0000135 = STATUS_DLL_NOT_FOUND)
img2webp.exe -version → exit = 0，输出 "WebP Encoder version: 1.1.0"
```

`imports(vwebp.exe) = KERNEL32.dll, OPENGL32.dll, freeglut.dll`，而 `tools/` 与 `release/` 里**都没有 freeglut.dll**。

更糟的是错误被吞掉了：`LaunchTool` 用 `UseShellExecute=false` 的 `Process.Start`，缺 DLL 时 `CreateProcess` 仍然成功（加载器错误发生在新进程里），所以**不抛异常、不弹框**。用户点「预览 WebP」→ 进程瞬间退出 → 界面毫无反应。

在装了 MSYS2 / conda / 某些开发工具的机器上 freeglut 恰好在 `PATH` 里，所以这个问题会被开发机掩盖。

### 🔴 P0-2：libwebp 1.1.0 带已知在野利用漏洞

| CVE | 类型 | 影响该项目的路径 | 修复版本 |
|---|---|---|---|
| CVE-2023-4863 | VP8L 解码器堆缓冲区溢出（CWE-787），Chromium 评级 Critical，CVSS 8.8，**CISA KEV 在野利用** | `vwebp` 预览任意用户提供的 webp；`img2webp` 解码输入的 webp 帧 | **1.3.2** |
| CVE-2023-1999 | 编码器 `ApplyFiltersAndEncode` UAF / double free | `img2webp` / `gif2webp` 编码路径 | **1.3.1** |
| CVE-2020-36328~36332 | 解码器越界读写 | — | 1.0.1（1.1.0 已含修复） |

「打开别人发来的 .webp 预览」正是这个应用的常规操作，1.1.0 状态下的实际风险高于一般工具软件。**这一项的优先级高于任何 UI 框架迁移。**

### 🟠 P1：三个工具的部署前置条件不一致

| exe | 干净 Windows 10 上能否运行 | 原因 |
|---|---|---|
| `img2webp.exe` | ⚠️ 需 VC++ 2015-2022 运行库 | 导入 `VCRUNTIME140.dll` |
| `gif2webp.exe` | ✅ 可以 | 只导入系统 `msvcrt.dll` |
| `vwebp.exe` | ❌ 不能 | 缺 `freeglut.dll` |

也就是说同一个发布包里，三个工具的门槛各不相同。README 写的"必须和 img2webp.exe 放在同一目录"并不足以描述真实前置条件。

### 🟡 P2：8 个 exe 从未被调用

`cwebp` / `dwebp` / `webpmux` / `webpinfo` / `webp_quality` / `get_disto` / `anim_diff` / `anim_dump` 共 3.1 MB（占 66%）在代码里零引用。其中 `webpinfo` 其实很适合替换掉 vwebp 的部分用途（只读探测），`get_disto` 可用于回归对比。

---

## 3. 四种落地形态

「源码依赖」在 C# 项目里没有字面意义上的实现，只有四种落地路径：

| 形态 | 做法 | 人日 | C# 改动 | 适用 |
|---|---|---:|---|---|
| **0 止血** | 直接换官方 1.6.0 预编译 zip | 0.1 | 0 | 只想修 CVE |
| **A 源码构建 + 保留 CLI** ⭐ | submodule 源码 + CMake 构建出 3 个 exe，进程模型不变 | 2–3.5 | ≈0 | 要可审计、可裁剪、可打补丁 |
| **B 源码构建 + P/Invoke** | 构建 `libwebp.dll`，C# 直接调 `WebPAnimEncoder` | 8–12 | 大（`WebpArgs` 与 12 个单测作废） | 要进度回调、去子进程 |
| **C 换托管实现** | NuGet `SixLabors.ImageSharp`（含 WebP 编解码与动画） | 3–5 | 中 | 要跨平台、去原生依赖 |

> 注意形态 C 严格来说不是"libwebp 源码依赖"，但它能一并解决 vwebp 的三个问题（缺 DLL、静态链接冲突、CVE 暴露面）。如果最终目标是"零原生二进制"，C 比 B 划算得多。

**推荐：0 → A 两步走**，同时把 vwebp 从依赖清单里移除（见 §5.6）。

---

## 4. 受影响文件清单

| 文件 | 影响 | 改动 |
|---|---|---|
| `tools/*.exe` | 产物来源 | 用源码构建的 3 个（或保留 11 个）替换，记录版本与校验和 |
| `tools/libwebp/` | 新增 | git submodule，pin `v1.6.0` |
| `tools/libwebp.version` | 新增 | 版本 + 3 个 exe 的 SHA256 |
| `scripts/build-libwebp.ps1` | 新增 | CMake 构建 + 产物断言 |
| `THIRD-PARTY-NOTICES.md` / `LICENSE-libwebp` | 新增 | BSD-3-Clause 全文 + 版权声明（当前仓库完全没有许可文件） |
| `webptool/webptool.csproj` | 轻微 | 加产物存在性断言 Target（`<None Include="..\tools\*.exe">` 本身不用改） |
| `publish.ps1` | 中 | `Copy-Item *.exe` → 白名单 3 个 + 存在性断言 |
| `.github/workflows/build.yml` | 中 | 新增 `libwebp` job，`publish` 改 `needs: [test, libwebp]` |
| `.gitattributes` | 小 | `tools/libwebp/** -text`，避免 vendored 源码被 CRLF 归一化 |
| `.gitignore` | 小 | `tools/libwebp-build/` |
| `README.md` | 小 | 补构建前置条件、libwebp 版本、许可声明 |
| `webptool/MainWindow.Convert.cs` | **0 行** | 形态 A 下 `ToolPath` / `RunToolAsync` 完全不用改 |
| `webptool/WebpArgs.cs` | **0 行** | 命令行契约在 1.1.0→1.6.0 无破坏性变更 |
| `webptool.tests/*` | 0 行 | 12 个用例只校验参数串，不受版本影响 |

---

## 5. 构建配置变更点（形态 A）

### 5.1 CMake 选项矩阵

只需要 3 个目标，其余全部关掉：

```powershell
-DWEBP_BUILD_IMG2WEBP=ON
-DWEBP_BUILD_GIF2WEBP=ON
-DWEBP_BUILD_VWEBP=OFF        # 见 5.3，静态链接会强制关掉它
-DWEBP_BUILD_ANIM_UTILS=OFF   # anim_diff / anim_dump
-DWEBP_BUILD_CWEBP=OFF
-DWEBP_BUILD_DWEBP=OFF
-DWEBP_BUILD_WEBPINFO=OFF
-DWEBP_BUILD_WEBPMUX=OFF
-DWEBP_BUILD_EXTRAS=OFF
```

各目标的真实外部依赖（来自 v1.6.0 `CMakeLists.txt` + `cmake/deps.cmake`）：

| 目标 | 必需依赖 | 缺了会怎样 |
|---|---|---|
| `img2webp` | **libpng**（PNG 帧）、libjpeg-turbo（JPG 帧）、libwebpmux | ⚠️ **仍能编译成功**，但运行时解不了 PNG → 报 "Could not process file" |
| `gif2webp` | **giflib** | ⚠️ CMake **静默关闭目标**（`if(WEBP_BUILD_GIF2WEBP AND NOT GIF_FOUND) set(... OFF)`）→ 产物里没有 `gif2webp.exe` |
| `vwebp` | **freeglut** + OpenGL | ⚠️ 静默关闭；且静态链接时被无条件关闭 |

**这是最关键的一条**：缺依赖时 CMake 不报错，只是少产物。CI 会一路绿灯，直到用户点「GIF 转 WebP」才炸「找不到 gif2webp.exe」。所以产物断言是必须项，不是可选项。

### 5.2 CRT 必须是 `/MT`

现有 exe 里 `gif2webp` 默认就用系统 `msvcrt`，而 `img2webp` 用 `VCRUNTIME140`。如果用默认 MSVC 配置（`/MD`）重新构建，`img2webp.exe` 会继续依赖 VC++ 运行库。想彻底去掉前置条件，用 vcpkg 的 `x64-windows-static` triple（它会设置 `CMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded`）。

### 5.3 `vwebp` 与「静态单文件」天生互斥

`CMakeLists.txt` 里有一句无条件的：

```cmake
if(WEBP_LINK_STATIC)
  set(WEBP_BUILD_VWEBP OFF)   # vwebp does not compile on Ubuntu with static libraries
endif()
```

`WEBP_LINK_STATIC` 默认值 = `NOT BUILD_SHARED_LIBS` = `ON`。所以想要 vwebp 就必须开 `BUILD_SHARED_LIBS=ON`，然后随包分发 `libwebp.dll`、`libwebpdemux.dll`、`libwebpmux.dll`、`libsharpyuv.dll`、`freeglut.dll` —— 与"绿色单文件"目标直接冲突。

这就是为什么官方预编译包能同时提供两者（走 `makefile.unix`），而 CMake 路径做不到。

### 5.4 可抄的构建脚本 `scripts/build-libwebp.ps1`

```powershell
param(
    [string]$Version   = 'v1.6.0',
    [string]$SourceDir = (Join-Path $PSScriptRoot '..\tools\libwebp'),
    [string]$BuildDir  = (Join-Path $PSScriptRoot '..\tools\libwebp-build'),
    [string]$OutDir    = (Join-Path $PSScriptRoot '..\tools')
)
$ErrorActionPreference = 'Stop'
if (-not $env:VCPKG_ROOT) { throw '未设置 VCPKG_ROOT（需要 vcpkg 提供 libpng / giflib）' }

$common = @(
    "-DCMAKE_TOOLCHAIN_FILE=$env:VCPKG_ROOT\scripts\buildsystems\vcpkg.cmake"
    '-DWEBP_BUILD_ANIM_UTILS=OFF','-DWEBP_BUILD_CWEBP=OFF','-DWEBP_BUILD_DWEBP=OFF'
    '-DWEBP_BUILD_WEBPINFO=OFF','-DWEBP_BUILD_WEBPMUX=OFF','-DWEBP_BUILD_EXTRAS=OFF'
)

# 静态构建：img2webp + gif2webp，/MT，无 DLL 依赖
cmake -S $SourceDir -B "$BuildDir\static" -G 'Visual Studio 17 2022' -A x64 @common `
      -DVCPKG_TARGET_TRIPLET=x64-windows-static `
      -DWEBP_LINK_STATIC=ON -DWEBP_BUILD_VWEBP=OFF `
      -DWEBP_BUILD_IMG2WEBP=ON -DWEBP_BUILD_GIF2WEBP=ON
if ($LASTEXITCODE) { throw 'CMake configure 失败' }
cmake --build "$BuildDir\static" --config Release --parallel
if ($LASTEXITCODE) { throw 'CMake build 失败' }

Copy-Item "$BuildDir\static\Release\img2webp.exe" $OutDir -Force
Copy-Item "$BuildDir\static\Release\gif2webp.exe" $OutDir -Force

# CMake 缺依赖时只静默关目标，不报错 —— 这里必须自己断言
$required = 'img2webp.exe','gif2webp.exe'
foreach ($name in $required) {
    if (-not (Test-Path (Join-Path $OutDir $name))) {
        throw "构建产物缺失：$name（多半是 libpng / giflib 未被 vcpkg 找到，检查 configure 日志里的 GIF_FOUND）"
    }
}
```

### 5.5 csproj 加产物断言（避免"能 build、跑就炸"）

```xml
<Target Name="CheckLibwebpTools" BeforeTargets="BeforeBuild"
        Condition="'$(SkipToolCheck)' != 'true'">
  <Error Condition="!Exists('$(MSBuildProjectDirectory)\..\tools\img2webp.exe')"
         Text="缺少 tools\img2webp.exe。请运行 scripts\build-libwebp.ps1，或从 release 包取回预编译工具。" />
  <Error Condition="!Exists('$(MSBuildProjectDirectory)\..\tools\gif2webp.exe')"
         Text="缺少 tools\gif2webp.exe。" />
</Target>
```

### 5.6 publish.ps1 换成白名单 + 断言

```powershell
# 原：Copy-Item (Join-Path $tools '*.exe') $out -Force
$requiredTools = @('img2webp.exe', 'gif2webp.exe')   # vwebp 见下
foreach ($name in $requiredTools) {
    $src = Join-Path $tools $name
    if (-not (Test-Path $src)) { throw "缺少必需工具：$src" }
    Copy-Item $src $out -Force
}
if ($Runtime -ne 'win-x64') { throw "tools/ 只有 x64 二进制，当前 Runtime=$Runtime 不可用" }
```

最后一行顺手修掉一个现存隐患：`publish.ps1` 的 `-Runtime` 可传 `win-arm64`，但 tools 全是 x64，会静默打出坏包。

### 5.7 CI

```yaml
  libwebp:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
        with: { submodules: recursive }
      - uses: actions/cache@v4
        with:
          path: tools/libwebp-build
          key: libwebp-${{ hashFiles('tools/libwebp.version') }}
      - uses: ilammy/msvc-dev-cmd@v1
      - run: pwsh -File scripts/build-libwebp.ps1
      - uses: actions/upload-artifact@v4
        with: { name: libwebp-tools, path: 'tools/*.exe' }

  publish:
    needs: [test, libwebp]
    # ... 其余不变，先 download-artifact name: libwebp-tools path: tools/
```

`windows-latest` 已自带 vcpkg（`$env:VCPKG_INSTALLATION_ROOT`）与 CMake，但首次 `vcpkg install libpng giflib` 需要编译，约 3–8 分钟 → 必须缓存。

### 5.8 源码引入方式

```bash
git submodule add https://chromium.googlesource.com/webm/libwebp tools/libwebp
git -C tools/libwebp checkout v1.6.0
echo "tools/libwebp-build/" >> .gitignore
printf 'tools/libwebp/** -text\n' >> .gitattributes
```

用 submodule 而非直接入库：libwebp 源码树含测试图片，几十 MB，直接入库会让这个目前 4.7 MB 的仓库膨胀一个数量级。

---

## 6. 版本兼容性影响（1.1.0 → 1.6.0）

### ✅ 不影响的

| 项 | 说明 |
|---|---|
| 命令行契约 | 本项目用到的 `-loop` / `-d` / `-lossless` / `-lossy` / `-q` / `-o` 在 1.1.0→1.6.0 之间**未移除、未改名**。`WebpArgs` 与 12 个单测零改动 |
| C# 代码 | 全靠进程边界，无 ABI 耦合 |
| 容器格式 | WebP/RIFF 容器规范未变，产物仍可被浏览器/`webpinfo` 读取 |
| 最低 OS | libwebp 仍支持 Win7+，不提高门槛 |
| 参数语义 | `-d` 仍是"作用于后续帧"，`-loop 0` 仍是无限制，`gif2webp` 仍无 `-lossless`/`-loop` |

### ⚠️ 会变的

| 项 | 变化 | 对本项目的影响 |
|---|---|---|
| **输出字节** | 1.5.0 移除无损编码的浮点运算、改进压缩；1.6.0 修了 `-mt` 与单线程结果不一致的问题 | 同参数产物的体积和哈希都会变。如果做过"体积/画质基线"或用户对产物大小有预期，需要重新记录基线 |
| 新增可选开关 | `-sharp_yuv`、`-near_lossless`（1.3.1 起 img2webp 支持） | 可后续作为新功能，但不改不影响 |
| 输入校验严格度 | 新版本对畸形输入更严格 | 极少量 1.1.0 能过、1.6.0 报错的边缘输入会变成明确错误（属于改进） |
| 库结构 | 1.3.0 引入 `libsharpyuv`，libwebp 依赖它 | **仅形态 B 相关**：P/Invoke 时 DLL 从 3 个变 4 个 |
| ABI | 1.3.0 / 1.5.0 / 1.6.0 均为 binary compatible release | 形态 B 下换 DLL 不需重编 C# |

### 版本选择

`v1.6.0`（2025-06-30）是当前最新稳定版；`1.5.0` 有无损 `-mt` 结果与单线程不一致的回归（1.6.0 修复），**不建议停在 1.5.0**。

---

## 7. 潜在风险

| # | 风险 | 影响 | 缓解 |
|---|---|---|---|
| R1 | **构建门槛从"装 .NET SDK"升级为"VS C++ 工作负载 + CMake + vcpkg + 网络"** | 当前 `dotnet build` 即可开发；改造后新贡献者跑不起来 | 二进制仍入库（只把构建脚本入库），`SkipToolCheck` 逃生开关，README 写清两条路径 |
| R2 | **CMake 静默降级** | 缺 giflib/libpng 时构建成功但产物缺失或功能残缺，CI 全绿 | 构建脚本断言产物 + 构建后跑一次 `img2webp` 真实转码 |
| R3 | **vwebp 与静态链接互斥** | 要 vwebp 就得带 5 个 DLL，破坏单文件形态 | 见 §8，直接移除 vwebp |
| R4 | `/MD` 默认值 | 新构建的 img2webp 仍依赖 VC++ Redist | 用 `x64-windows-static` triple / `CMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded` |
| R5 | **产物字节变化** | 体积基线、用户预期、"字节级一致"回归基准失效 | 升级后重建基线并写入 README；回归只校验"可解码 + 帧数/时长/尺寸正确" |
| R6 | 仓库体积 | submodule 仍会让 `git clone --recursive` 变慢 | 默认不递归，CI 才递归 |
| R7 | **许可合规** | libwebp BSD-3-Clause，再分发必须附版权与许可全文；当前仓库连一个 LICENSE 都没有 | 新增 `THIRD-PARTY-NOTICES.md` + 发布包里放一份 |
| R8 | 架构锁定 | tools 只有 x64，`publish.ps1 -Runtime win-arm64` 会静默出坏包 | publish.ps1 加断言（§5.6） |
| R9 | CI 时长 | vcpkg 首次编译 3–8 分钟 | actions/cache 缓存 `tools/libwebp-build` + vcpkg 二进制缓存 |

---

## 8. 关于 vwebp：建议直接移除

它是唯一同时踩三个坑的组件：缺 `freeglut.dll`（实测 0xC0000135）、与静态链接互斥、且是 CVE-2023-4863 最直接的用户可达路径（打开任意 webp 就解码）。

| 方案 | 改动 | 评价 |
|---|---|---|
| a) 随包附 `freeglut.dll` | 多分发 1 个 DLL（约 250 KB），且 vwebp 必须动态链接 libwebp → 再多 4 个 DLL | ❌ 5 个 DLL 换一个预览功能，不划算 |
| b) 自己静态链接 GLUT 重建 | 需要 patch `CMakeLists.txt` 去掉那条强制关闭，自己维护补丁 | ⚠️ 可做但持续维护成本高 |
| c) 预览改为系统默认程序打开 | `Process.Start(new ProcessStartInfo(path){ UseShellExecute = true })` | ✅ 改动最小，但依赖用户装了 webp 关联程序 |
| d) 应用内预览（ImageSharp 解码 + WPF Image 显示） | 新增 1 个 NuGet 包 + 一个预览窗口 | ✅ 体验最好，且顺带让缩略图支持 webp（当前 `.webp` 缩略图是缺失的） |

倾向 c 或 d。d 的价值不止于预览——现有 `ImageItem` 缩略图对 `.webp` 文件是空的（WPF 的 WIC 不解 webp），用 ImageSharp 可以一并补上。

---

## 9. 实施步骤与验证标准

| 阶段 | 内容 | 人日 | 验证标准 |
|---|---|---:|---|
| 1 止血 | 换官方 1.6.0 预编译；删掉未用的 8 个 exe；补 `THIRD-PARTY-NOTICES.md` | 0.1 | 三个 exe `-version` ≥ 1.6.0；发布包体积从 4.9 MB 降到 ~2.2 MB |
| 2 修 vwebp | 按 §8 选定方案，移除 `vwebp.exe` 依赖 | 0.2–1 | 点「预览」有明确反馈，不再静默失败 |
| 3 源码化 | submodule + `scripts/build-libwebp.ps1` + 本地跑通 | 1–2 | 本机从零构建出两个 exe，`imports` 只剩系统 DLL |
| 4 CI + 打包 | `libwebp` job、缓存、publish 白名单、csproj 断言、arm64 拦截 | 0.5–1 | tag 触发的产物与本地构建 SHA256 一致 |
| 5 回归 | 版本升级后的行为回归 | 0.5 | 见下 |

**阶段 5 回归清单（必须全部通过）**

1. `img2webp.exe -version` / `gif2webp.exe -version` 输出 ≥ 1.6.0
2. `imports` 检查：两个 exe 只依赖 `KERNEL32` / `USER32` / `SHELL32` 等系统 DLL，无 `VCRUNTIME140`、无 `freeglut`
3. 干净虚拟机（**未装 VC++ Redist、无 GLUT**）上三个功能全部可用
4. `test_img/` 24 帧序列：生成成功、`webpinfo -summary` 通过、帧数 24、每帧时长 42ms、循环次数正确
5. GIF 转换：输出文件名沿用原文件、循环次数继承源文件
6. 现有 12 个单测全绿（`WebpArgs` 契约未变）
7. 帧尺寸不一致的报错文案不变
8. 10 分钟超时 / 取消 / 关窗杀进程三条路径行为不变
9. 记录新的体积基线（同参数产物大小），写入 README
10. 产物 SHA256 写入 `tools/libwebp.version`，CI 校验

---

## 10. 如果只想修 CVE（最小改动）

不引入任何构建链，0.5 小时完成：

1. 下载 libwebp 1.6.0 官方 Windows x64 预编译包（或 `vcpkg install libwebp[tools]`），取 `img2webp.exe` / `gif2webp.exe`
2. 删掉 `tools/` 里 8 个未使用的 exe
3. 修 vwebp（§8），或临时补 `freeglut.dll` 应急
4. 新增 `THIRD-PARTY-NOTICES.md`，README 记录版本
5. 发布包体积：4.9 MB → 约 2.2 MB

这样能拿到 95% 的收益（CVE 修复 + 体积减半 + 许可合规）。源码依赖额外买到的是：**可审计、可裁剪、可打私有补丁、可复现构建**——如果这个项目需要长期维护或对外发布，这四点值得那 2–3 人日。
