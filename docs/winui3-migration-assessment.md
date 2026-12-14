# webptool-c → WinUI 3 迁移可行性与影响评估

> 评估基线：`4cc4bfb`（master），`dotnet build webptool.sln` 通过（0 警告 0 错误）。
> 评估环境：Windows 10 22H2（19045.5737），.NET SDK 11.0.101，运行时 8.0.34 / 10.0.16 / 11.0.1。
> 参考：Windows App SDK 2.2（2026-06-09 发布，最低 Win10 1809/17763）、官方《将 WPF 应用模式迁移到 WinUI 3》。

---

## 0. 结论先行

| 判定项 | 结论 | 说明 |
|---|---|---|
| 技术可行性 | ✅ 可行 | 无第三方 NuGet 依赖、无 WPF 独占的绘图/文档模型，逻辑层干净 |
| 工作量 | ⚠️ 13.5–21 人日 | 约 81% 代码行需要重写或改写，集中在 UI 层 |
| 风险 | ⚠️ 中高 | 最大风险不在写代码，而在**分发模型被迫改变**（4.9 MB 绿色包 → 数十 MB 级 + 运行时依赖） |
| 收益 | ❌ 收益偏低 | 该工具不依赖 Fluent 视觉、Mica、打包更新、触控，迁移后用户可感知提升有限 |
| 建议 | ⚠️ 有条件推进 | 先做阶段 0（抽 core 库，WPF 侧也有价值）；若目标只是"更好看/更清晰"，优先走 WPF 原地现代化而非换框架 |

**一句话**：这是一次"为了框架而换框架"的迁移——技术挡不住，但性价比需要先确认目的。

---

## 1. 当前项目画像

### 1.1 结构与规模

```
webptool.sln
├── webptool/            WPF 应用（net8.0-windows, UseWPF, WinExe, v1.1.0）
│   ├── App.xaml(.cs)              20 行   应用入口，StartupUri
│   ├── AssemblyInfo.cs            10 行   WPF ThemeInfo 特性
│   ├── MainWindow.xaml           136 行   单窗口 5 段布局
│   ├── MainWindow.xaml.cs       1672 行   列表/拖拽/缩略图/进程/对话框全在这
│   ├── ImageItem.cs               98 行   列表项 + BitmapSource 缩略图
│   ├── InsertionAdorner.cs        56 行   WPF Adorner 画拖拽插入线
│   ├── RangeObservableCollection 32 行   整批替换只发一次 Reset
│   ├── WebpArgs.cs                93 行   命令行拼装（纯函数）
│   └── FrameSizeCheck.cs          57 行   帧尺寸预检（纯函数）
├── webptool.tests/      xunit 2.9.2，引用主项目，120 行
├── tools/               libwebp CLI ×11（4.7 MB）
└── publish.ps1          单文件发布脚本
```

合计 2295 行，其中 `MainWindow.xaml.cs` 占 73%。

### 1.2 技术栈与依赖

| 项 | 现状 |
|---|---|
| 目标框架 | `net8.0-windows` |
| UI 框架 | WPF（`UseWPF=true`） |
| 第三方 NuGet | **0 个**（主项目无任何 PackageReference，仅测试项目有 xunit/Test.Sdk） |
| 外部依赖 | `img2webp.exe` / `gif2webp.exe` / `vwebp.exe` 等，`Process` 调用，路径基于 `AppDomain.CurrentDomain.BaseDirectory` |
| 并发模型 | `async/await` + `Task.Run` + `DispatcherTimer` + `CancellationTokenSource` |
| 发布产物 | `webptool.exe` **199 KB**（框架依赖单文件）+ tools 4.7 MB ≈ **4.9 MB** |
| CI | GitHub Actions `windows-latest` + `setup-dotnet 8.0.x`，打 tag 触发，上传 artifact |

零 NuGet 依赖是这次评估里最重要的好消息：不存在"依赖 A 不支持 WinUI 3"这类硬阻塞。

### 1.3 WPF 独占 API 使用面（迁移成本的真正来源）

| WPF 能力 | 用量 | WinUI 3 是否有对应 | 处置 |
|---|---|---|---|
| `MessageBox.Show` | **16 处** | ❌ 无 | P/Invoke `MessageBoxW`（保留同步模态语义，改动最小）或 `ContentDialog`（需 async 化全部调用点） |
| `Microsoft.Win32.OpenFileDialog` | 3 处 | ⚠️ 需换 `FileOpenPicker` + `InitializeWithWindow`，且返回异步 | 方法签名改 `async` |
| `Microsoft.Win32.OpenFolderDialog`（.NET 8 WPF 专有） | 1 处 | ❌ 无 | `FolderPicker` 或 Win32 `IFileOpenDialog(FOS_PICKFOLDERS)` |
| `Adorner` / `AdornerLayer` | 90 行 | ❌ 无 Adorner 机制 | 改 Canvas/Rectangle 覆盖层 + `TransformToVisual` 定位 |
| `ListView.View` + `GridView` + 5 个 `GridViewColumn` | 45 行 XAML | ❌ 无 GridView 视图模式 | `ListView.ItemTemplate` 内手写 Grid + 手写表头，列宽手动对齐 |
| `ContextMenu` / `MenuItem` / `Separator` | 10 行 | ✅ `MenuFlyout` 系列 | 重写 XAML |
| `StatusBar` / `Label` | 9 处 | ❌ 无 | Grid 底部 `TextBlock` / `InfoBar`；`TextBlock` 替代 Label |
| `SystemParameters.MinimumHorizontalDragDistance` | 2 处 | ❌ 无 `SystemParameters` | P/Invoke `GetSystemMetrics(SM_CXDRAG/SM_CYDRAG)` |
| `UIElement.InputHitTest` | 1 处 | ❌ 无 | `VisualTreeHelper.FindElementsInHostCoordinates` |
| `TranslatePoint` | 3 处 | ⚠️ 需 `TransformToVisual().TransformPoint()` | 小改 |
| `DataObject` + `DataFormats.FileDrop` | 外部拖放 20 行 | ⚠️ `DataPackage` + `StorageItems`（异步取路径） | `GetStorageItemsAsync` 改 async |
| 自定义拖拽格式 `webptool/ImageItemPath` | 60 行 | ⚠️ `DataPackage.SetData` 进程内可用但有坑 | 改为字段持有被拖项，更稳 |
| `BitmapImage` + `DecodePixelWidth` + `Freeze` | 45 行 | ⚠️ 无 `Freeze`、**不能后台线程创建** | `BitmapDecoder`→`SoftwareBitmap`（后台）+ `SoftwareBitmapSource.SetBitmapAsync`（UI 线程）；或引 ImageSharp |
| `BitmapFrame.Create(DelayCreation)` 探尺寸 | 15 行 | ⚠️ 同上 | 同上；统一到一个解码实现 |
| `Cursor = Cursors.Wait` | 1 处 | ⚠️ `ProtectedCursor` 是 protected | 派生控件或 P/Invoke `SetCursor` |
| `DispatcherTimer` | 2 处 | ✅ 同名可用 | 基本原样 |
| `Application.StartupUri` / `ThemeInfo` | — | ❌ 应用模型不同 | `App.OnLaunched` + 手动建窗；删 ThemeInfo |
| `DynamicResource SystemColors.ControlLightBrushKey` | 1 处 | ❌ 无 SystemColors | `ThemeResource` |

### 1.4 可零改动复用的部分

`WebpArgs`、`FrameSizeCheck`、`RangeObservableCollection`、`NaturalCompare`、路径/文件名合法性校验、`Process` 启动与超时/取消、`TryReadInt` 系列 —— 约 **300 行（13%）**，全部只依赖 BCL。

---

## 2. 影响范围（按文件）

| 文件 | 行数 | 处置 | 预计改动 |
|---|---:|---|---|
| `MainWindow.xaml` | 136 | 整体重写（保留视觉结构） | 100% |
| `MainWindow.xaml.cs` | 1672 | 分区处置：进程/校验/排序平移，UI/拖拽/缩略图/对话框重写 | 55–65% |
| `ImageItem.cs` | 98 | 缩略图属性类型 `BitmapSource` → `ImageSource`/`SoftwareBitmapSource` | 1–3 行 |
| `InsertionAdorner.cs` | 56 | 删除，改 XAML 覆盖层 | 全量 |
| `WebpArgs.cs` | 93 | 移入 core 库，原样 | 0 |
| `FrameSizeCheck.cs` | 57 | 移入 core 库，原样 | 0 |
| `RangeObservableCollection.cs` | 32 | 移入 core 库，原样 | 0 |
| `App.xaml(.cs)` | 20 | 应用模型重写 | 全量 |
| `AssemblyInfo.cs` | 10 | 删除 | — |
| `tests/WebpArgsTests.cs` | 120 | 原样，仅改引用目标为 core 库 | 1 行 |

按行汇总：**零改动 13% / 小改 6% / 需重写 81%**。

---

## 3. 风险与兼容性

### 3.1 高风险

| # | 风险 | 影响 | 缓解 |
|---|---|---|---|
| R1 | **分发模型被迫改变** | 现在 199 KB exe + 用户装 .NET 8 桌面运行时即可双击用；WinUI 3 只有两条路：框架依赖（须额外装 Windows App Runtime）或自包含（体积 4.9 MB → 数十~上百 MB）。`PublishSingleFile` 只在"未打包 + 自包含"下支持，且首次启动要解压到临时目录，冷启动变慢 | 提前做垂直切片实测体积/启动；README、publish.ps1、CI artifact 全部要改 |
| R2 | **WinAppSDK 版本锁死** | 自包含意味着 WinAppSDK 的安全更新只能靠重新发版，不能随系统更新 | 固定版本 + 定期跟版；CI 记录版本号 |
| R3 | **拖拽排序回归** | 这一个功能同时踩 4 类 API 替换（Adorner→Canvas、InputHitTest→FindElementsInHostCoordinates、SystemParameters→GetSystemMetrics、FileDrop→异步 StorageItems），且现有 400 行逻辑**无任何单测** | 先把交互行为写成 12 条验收清单，再逐条对照实现；优先做"能拖能放"，插入线与自动滚动作为独立增量 |
| R4 | **缩略图线程模型** | WinUI 对象亲和性严格，`ImageSource` 不能后台创建，现有"后台解码 + Freeze 跨线程"的写法直接失效 | 走 `SoftwareBitmap` + `SoftwareBitmapSource`；或引 ImageSharp 统一解码（顺带解决 webp 缩略图缺失） |
| R5 | **测试工程断链** | xunit 无法引用 WinUI exe，现有测试会直接编译不过 | 必须先抽 `webptool.core`，这是结构性前置条件，也是阶段 0 |
| R6 | **同步→异步语义漂移** | `MessageBox`/`OpenFileDialog` 是同步阻塞，改成 `ContentDialog`/Picker 后变 async，"确认覆盖 → 预检 → 生成"这条链的时序容易变 | 对话框优先用 P/Invoke `MessageBoxW` 保持同步；Picker 只把签名改 async，不加并发 |
| R7 | **无 XAML 设计器** | VS 不提供 WinUI 3 设计视图，136 行手写 XAML 只能靠跑起来看 | 布局先做静态骨架，再填数据 |

### 3.2 中风险

- **Windows 10 体验**：WinAppSDK 2.2 最低支持 1809（本机 19045 满足），但 Win10 22H2 已于 2025-10 结束支持；Win10 上缺 Segoe UI Variable，字体回退会影响观感。
- **解包应用的 Picker**：需要 `InitializeWithWindow` 传 HWND；历史上存在焦点/管理员权限相关的坑（1.8.11 才修"关闭文件对话框后窗口失焦"）。
- **列宽与 DPI**：现有固定像素列宽（44/68/220/80/250）在 150% 缩放下会显挤；WinUI 默认 PerMonitorV2，理论更好，但布局要改成相对宽度。
- **CI 工具链**：`windows-latest` 需要 Windows SDK 与 Windows App SDK 组件；`setup-dotnet 8.0.x` 是否够用取决于选定的 WinAppSDK 大版本（1.8 支持 net8；2.x 需确认 .NET 版本要求）。
- **无包身份限制**：未打包应用不能用基于清单的能力（自动更新、文件关联）——本项目用不到，不构成阻塞。

### 3.3 低风险

进程调用与超时、取消与杀进程、路径校验、参数拼装、自然排序、去重逻辑——全部与 UI 框架无关，可平移。

---

## 4. 工作量估算（单人，含自测）

| 阶段 | 内容 | 人日 |
|---|---|---:|
| P0 | 抽 `webptool.core` + 测试改造 | 0.5–1 |
| P1 | WinUI 骨架：项目/窗口/布局/参数区/状态栏/进度条 | 2–3 |
| P2 | 列表数据 + 缩略图管线 | 3–4 |
| P3 | 拖拽排序 / 右键菜单 / 键盘 / 自动滚动 | 3–5 |
| P4 | 对话框 + 三个 Picker + 输出校验 + 生成链路 | 2–3 |
| P5 | 打磨：DPI、字体、忙碌光标、主题 | 2–3 |
| P6 | 发布链路：自包含单文件、体积优化、CI | 1–2 |
| **合计** | | **13.5–21** |

对照：**保持 WPF 升级到 .NET 10 + 换主题**约 0.5–1 人日。

---

## 5. 分阶段迁移方案

### 阶段 0（P0，前置且独立价值）抽 core 类库
- 新建 `webptool.core`（`net8.0`），迁入 `WebpArgs`、`FrameSizeCheck`、`ImageItem`（去掉 `BitmapSource`，改持路径 + 尺寸）、`RangeObservableCollection`、`NaturalCompare`、路径校验。
- `webptool`（WPF）与 `webptool.tests` 改为引用 core。
- **验证标准**：`dotnet test` 全绿且测试项目不再引用任何 WPF 程序集；WPF 版行为零变化（走一遍 12 条交互清单）。
- **说明**：即使最终不迁移 WinUI，这一步也有收益（逻辑可单测、可复用到别的 UI）。

### 阶段 1（P1）骨架跑通
- 新建 `webptool.winui`（`net8.0-windows10.0.19041.0`，WinAppSDK 固定版本，未打包）。
- `App.OnLaunched` 建窗 + `Activate`；Grid 5 段布局复刻；参数区（TextBox/CheckBox）、状态栏、进度条。
- **验证**：能启动、能输入、非法值有提示（先接一个 MessageBoxW 验证互操作通路）。

### 阶段 2（P1）列表与缩略图
- items 绑定、追加/去重/自然排序/重编号/清空；ListView + ItemTemplate Grid + 手写表头。
- 缩略图：后台 `BitmapDecoder` → `SoftwareBitmap`，UI 线程 `SoftwareBitmapSource.SetBitmapAsync`。
- **验证**：拖入 500 张，首屏 ≤ 2s 有缩略图；内存不超过 WPF 版 1.5×；无跨线程异常；坏图不崩。

### 阶段 3（P2）列表交互
- 拖拽排序（覆盖层插入线、边缘自动滚动、命中测试定位插入点）、右键 MenuFlyout、Del 键、上移/下移、按名重排、`manualOrder` 语义。
- **验证**：12 条交互清单逐条通过；1000 行列表拖拽无肉眼卡顿；Esc 取消后插入线与定时器都收干净。

### 阶段 4（P0，决定"能不能用"）业务链路
- 三个 Picker、输出目录/文件名校验、覆盖确认、帧尺寸预检、`img2webp`/`gif2webp` 调用、10 分钟超时、取消、关窗确认。
- **验证标准（硬门槛）**：同一组输入、同一 tools 版本，WinUI 版与 WPF 版生成的 webp **字节级一致**；错误输出回显文案一致；超时/取消/关窗三条路径行为一致。

### 阶段 5（P3）打磨与发布
- DPI、字体、忙碌光标、主题适配；`publish.ps1` 增加 WinUI 分支（未打包 + 自包含 + 单文件）；CI 更新。
- **验证**：干净 Win10 22H2 与 Win11 机器上双击即用（无缺 VC++ 运行库、无缺 WebView2）；记录体积与冷启动耗时并与 4.9 MB / 现状对比。

### 优先级
`P0 = 阶段 0 + 阶段 4`（结构 + 等价性）→ `P1 = 阶段 1、2` → `P2 = 阶段 3`（体验）→ `P3 = 阶段 5`（观感/体积）。

---

## 6. 建议路径

微软官方《选择你的迁移路径》给出三条：①升级到现代 .NET ②原地现代化（保留 UI 框架，引入 Windows App SDK 能力）③迁移 UI 到 WinUI 3，并明确"你不需要一定迁移到 WinUI 3，WPF 与 WinForms 在现代 .NET 上完全支持"。

对本项目：

1. **若目的是"更好看 / 高 DPI 更清晰"** → 走路径 ②：`.NET 8 → .NET 10` + Fluent 主题（WPF-UI / ModernWpf），1–2 人日，体积不增，零分发风险。
2. **若目的是"长期押注 WinUI / 要上商店"** → 按阶段 0 → 1 → 2 → 4 → 3 → 5 推进，但**先做 2 小时垂直切片**（参数区 + 一个按钮 + 真实生成 + 发布打包），实测体积、冷启动、签名、CI，再决定是否全量。
3. **若目的是"跨平台"** → WPF 与 WinUI 3 都不满足；这个项目的逻辑层干净（13% 纯 BCL），Avalonia 的迁移成本与 WinUI 3 相当但能顺带拿到跨平台。

---

## 7. 待补充信息（会改变结论的部分）

| # | 需要确认 | 为什么影响结论 |
|---|---|---|
| 1 | 迁移的**真实目的**（外观 / 触控 / 商店分发 / 团队技术栈统一 / 招人） | 决定"值不值得"，目前看收益端最薄弱 |
| 2 | 是否接受用户额外安装 **Windows App Runtime** | 决定选框架依赖还是自包含，直接决定体积（数十 MB）与安装体验 |
| 3 | 体积预算：是否必须保持"绿色单文件、几 MB"形态 | 若是硬约束，WinUI 3 基本不成立 |
| 4 | 最低支持 Windows 版本（1809 / 22H2 / 仅 Win11） | 决定可用特性与字体/视觉回退策略 |
| 5 | 分发渠道（GitHub Release zip / MSIX / 商店） | 决定是否需要签名、是否可打包 |
| 6 | 是否有跨平台规划 | 有则直接排除 WPF/WinUI，选 Avalonia |
| 7 | 12 条交互里的**隐含契约**（窗口尺寸记忆、快捷键、vwebp 查看器行为） | 决定"1:1 复刻"的范围 |
| 8 | CI/本地是否有 Windows App SDK 工作负载与 Windows SDK 10.0.19041+ | 本机仅 SDK 11.0.101，需确认是否允许升/装组件 |
| 9 | `tools/` 下 11 个 exe 是否都要随包（`anim_diff`/`anim_dump`/`get_disto` 像是开发工具） | 4.7 MB 里可能能砍掉一半 |
| 10 | 真实用户反馈的痛点清单 | 决定哪些细节必须保留、哪些可以借机改掉 |

---

## 附：12 条交互验收清单（迁移前后都适用）

1. 拖文件夹进窗口 → 取顶层图片；空文件夹有明确提示
2. 重复路径（不区分大小写）被忽略，状态栏说清"为什么没新增"
3. 默认按文件名自然排序（`BG1_00010` 在 `BG1_00002` 之后）
4. 手动调序后，追加的图片只排到末尾，不再按名重排
5. 右键先选中指针所指行，「移除选中」删的是这一行
6. Del 键移除选中项；有空列表时的提示
7. 拖拽排序：插入线跟随指针、松手落到正确位置、Esc 取消后插入线消失
8. 拖拽靠近列表上下边缘自动滚动，离开即停
9. 转换中：按钮/参数全锁、进度条可见、状态栏显示已用时、可点取消
10. 帧尺寸不一致时指出是第几张、各自尺寸
11. 输出路径与输入同名时拦截；已存在时询问覆盖
12. 关窗前若在转换，先确认；确认后杀进程、取消缩略图任务、不再弹任何框
