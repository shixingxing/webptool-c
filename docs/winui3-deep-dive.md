# WinUI 3 重新分析：定位、架构、迁移判断（v2）

> 基线：`45034f8`（sln 格式修复已推送）。项目当前为 **1.2.0**、`net8.0-windows`、`UseWPF=true`、libwebp 1.6.0。
> 资料核对时间：2026-12-14；本文取代 `docs/winui3-migration-assessment.md`（v1）中已过期的版本与比例数据。

---

## 0. 结论先行

| 判定 | v2 结论 | 相对 v1 的变化 |
|---|---|---|
| WinUI 3 是什么 | Windows App SDK 中的**本机 UI 框架**（Fluent、XAML、WinRT），不是 WPF 的升级版，而是 UWP XAML 血缘的独立栈 | v1 未展开架构定位 |
| 本项目该不该迁 | ❌ **仍不建议全量迁移**。但理由变了：不是"工作量太大"，而是**收益与项目形态不匹配** —— 单窗口工具、无导航、无第三方控件、无 Fluent 诉求 | v1 结论保留，论证更具体 |
| 真正的 P0 | 🔴 **`.NET 8` 已于 2026-11 结束支持**。无论迁不迁 WinUI，都应先把 TFM 升到 `net10.0-windows`（LTS，支持到 2028-11） | ⚠️ v1 把升 .NET 当作备选，现在应提到最高优先级 |
| 版本基准 | Windows App SDK 最新稳定版 **2.7.2（2026-12-08）**；1.8 已进入 Maintenance 且 2026-09 停止 servicing | ⚠️ v1 写的"2.2 最新"已过期 |
| 工作量 | **12–18 人日**（v1 为 13.5–21）；partial 拆分使纯逻辑分离更彻底，但 UI 层仍要重写 | 略下调 |
| 技术可行性 | ✅ 仍可行，且**先抽 core 库**的价值比 v1 更高：现在纯逻辑已物理分离成 7 个文件，几乎可以直接搬 | 更乐观 |

---

## 1. 整体定位与核心架构

### 1.1 Windows App SDK 与 WinUI 3 的关系

```
┌─────────────────────────────────────────────────────────┐
│  应用层   WinUI 3 应用  │  WPF / WinForms / Win32 应用   │
├─────────────────────────────────────────────────────────┤
│  Windows App SDK                                        │
│   WinUI 3 │ App Lifecycle │ Windowing(AppWindow)        │
│   MRT Core │ DWriteCore │ Notifications │ Widgets │ AI  │
├─────────────────────────────────────────────────────────┤
│  Win32 / WinRT / Windows SDK API + 框架包运行时          │
└─────────────────────────────────────────────────────────┘
```

关键认知（官方明确表述）：

- **Windows App SDK 不替代 Windows SDK**。WinUI 3 应用通常同时使用两者。
- **Windows App SDK 可供 WPF / WinForms / Win32 使用** —— 这是"原地现代化"路径的基础：不改 UI 框架也能拿通知、小组件、AppWindow、MSIX 等能力。
- **Windows App SDK 不支持 UWP 应用**；WinUI 2（UWP 的控件库）与 WinUI 3 二进制不兼容、命名空间不同。
- 最低 OS：**Windows 10 1809（17763）**，与 OS 自身是否还在支持期是两回事。

### 1.2 三条路径（官方决策指南）

| 路径 | 改动 | 风险 | 对本项目的判断 |
|---|---|---|---|
| ① 就地升级 | 运行时/项目格式/NuGet | 低–中 | ✅ **必须做**：net8.0 → net10.0 |
| ② 原地现代化 | 加 Windows App SDK / WinRT / MSIX，**不动 UI** | 低 | ⚠️ 可选：Mica、AppWindow 圆角标题栏、通知 |
| ③ 迁到 WinUI 3 | UI 框架、命名空间、控件、生命周期 | 中–高 | ❌ 无足够收益，除非产品要求 Fluent/商店 |

官方原文要点：**"无需迁移到 WinUI 3。新式 .NET 完全支持 WPF 和 WinForms，并继续接收功能更新。许多应用最好是升级到新式 .NET 并增量添加 Windows 应用 SDK 功能，而不更改 UI 框架。"**

---

## 2. 项目结构（WinUI 3 侧长什么样）

### 2.1 典型 csproj

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>
    <TargetPlatformMinVersion>10.0.17763.0</TargetPlatformMinVersion>
    <RootNamespace>webptool</RootNamespace>
    <UseWinUI>true</UseWinUI>                 <!-- 关键：换成 WinUI XAML 栈 -->
    <WindowsPackageType>None</WindowsPackageType>  <!-- 未打包；自动 bootstrap -->
    <Platforms>x86;x64;ARM64</Platforms>
    <RuntimeIdentifiers>win-x86;win-x64;win-arm64</RuntimeIdentifiers>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.WindowsAppSDK" Version="2.7.2" />
    <PackageReference Include="Microsoft.Windows.SDK.BuildTools" Version="..." />
  </ItemGroup>
</Project>
```

与本项目的 `net8.0-windows + UseWPF` 相比：**TargetFramework 要带 Windows SDK 版本后缀**，并新增 `UseWinUI` / `WindowsPackageType` / WinAppSDK 包引用。

### 2.2 文件布局对照

| 本项目现状 | WinUI 3 对应 | 说明 |
|---|---|---|
| `App.xaml` + `StartupUri="MainWindow.xaml"` | `App.xaml` + **`OnLaunched`** 中建窗并 `Activate()` | 无 `StartupUri` |
| `App.xaml` 空 Resources | 必须放 `<XamlControlsResources xmlns="using:Microsoft.UI.Xaml.Controls" />` | ⚠️ v1 完全遗漏。缺了它控件没有 Fluent 默认样式，界面会"裸奔" |
| `App.xaml.cs` 空类 | `App : Application`，持有 `Window` 引用并暴露（替代 `Application.Current.MainWindow`） | 窗口生命周期在 `Window.Closed` 处理 |
| `AssemblyInfo.cs` 的 `ThemeInfo` | 删除 | WPF 专属 |
| `MainWindow.xaml` 的 `Window` | `Microsoft.UI.Xaml.Window`，`Content` 只能挂**一个** UIElement | 现在是 5 行 Grid，正好可直接搬 |
| `MainWindow.Convert/.Drag/.Shell/.xaml.cs` | 同名 partial 可保留 | 逻辑大部分平移，命名空间换掉 |
| `app.ico` + `ApplicationIcon` | `AppWindow.SetIcon(path)` 或 `IconId` | 项目属性不再是 `ApplicationIcon` |

### 2.3 当前代码规模（v1 数据已过期）

上次报告之后主窗口已拆成 partial，版本号升到 1.2.0：

| 类别 | 文件 | 行数 | 占比 |
|---|---|---:|---:|
| 纯 BCL 逻辑 | `WebpArgs`/`FrameSizeCheck`/`NaturalComparer`/`ImageItemComparer`/`OutputName`/`ListReorder`/`RangeObservableCollection` | 400 | 12.7% |
| 数据模型 | `ImageItem` | 117 | 3.7% |
| UI 层 | `MainWindow.xaml` + 4 个 partial + `InsertionAdorner` | 2005 | **63.8%** |
| 应用壳 | `App.xaml(.cs)` + `AssemblyInfo` | 30 | 1.0% |
| 测试 | 7 个文件 / **70 个用例** | 590 | 18.8% |
| 合计 | | 3142 | 100% |

**修正**：v1 说"81% 需重写、1672 行在单一文件"，现在应改为 **"约 64% 的 UI 层需要重写；单文件已拆为 4 个 partial，纯逻辑已物理分离"**。这是有利变化。

---

## 3. 控件与样式模板

### 3.1 控件映射要点

| WPF | WinUI 3 | 判定 |
|---|---|---|
| `Button`/`TextBox`/`CheckBox`/`ProgressBar`/`Image`/`Grid`/`StackPanel` | 同名 | ✅ 名称相同、样式与 API 有差异 |
| `Label` | `TextBlock` | ✅ 官方文本控件清单无 Label（TextBlock/RichTextBlock/TextBox/RichEditBox/AutoSuggestBox/PasswordBox） |
| `StatusBar` | `InfoBar` + 自定义页脚 | ⚠️ 官方明确列为"无第一方等效" |
| `ContextMenu`/`MenuItem` | `MenuFlyout`/`MenuFlyoutItem`/`MenuFlyoutSeparator` | ✅ 需重写 XAML |
| `ListView.View` + `GridViewColumn` | 无此视图模式；用 `ListView`/`GridView`/`ItemsRepeater` + `ItemTemplate` 内 Grid | ⚠️ 表头要手写 |
| `DataGrid` | 无第一方；社区 `WinUI.TableView` | ⚠️ 本项目没用到 |
| `AdornerLayer` | 无等效；用 `Canvas`/`Grid` 覆盖层 | ⚠️ 官方建议还要处理输入、焦点、裁剪、滚动、无障碍 |
| `MessageBox` | `ContentDialog`（需 `XamlRoot`）或 Win32 P/Invoke | ⚠️ 同步语义丢失 |
| `PrintDialog` | `PrintManager` + 桌面互操作取 HWND | ⚠️ 本项目没用到 |

### 3.2 样式与资源系统（v1 遗漏较多）

- `XamlControlsResources` 必须在 App.xaml 加载（放在 MergedDictionaries 最前）。
- `Style.BasedOn` ✅ 支持；**隐式样式**（无 `x:Key`）✅ 支持。
- `DynamicResource` → `ThemeResource`（随浅色/深色/高对比度自动切换）；不变的值用 `StaticResource`。
- `DataTrigger` / `MultiTrigger` **不支持** → 用 CommunityToolkit 的 `DataTriggerBehavior`，或改为 VM 属性。
- `MultiBinding` / `PriorityBinding` **不支持** → 用 `x:Bind` 函数绑定（多参数、`Mode=OneWay`）或在 VM 里算好。
- `x:Static` → `x:Bind` 到静态属性；`{x:Static SystemColors...}` 改为主题画刷（如 `SystemControlForegroundBaseHighBrush`）或 `UISettings`。
- Fluent 材质：Mica / Acrylic 通过 `Window.SystemBackdrop` 设置（`MicaBackdrop` / `DesktopAcrylicBackdrop`）。
- 设计器：VS **不支持** WinUI 3 XAML 设计视图；但**支持 XAML 热重载**，Blend 只能看大纲。v1 只说了"没有设计器"，漏了热重载这条有效缓解手段。
- 新工具链：VS Code 的 WinApp 扩展 0.4（预览）提供 project-aware XAML IntelliSense，**完整支持需 .NET 10 SDK + C# WinUI 项目**。

---

## 4. 数据绑定

| 项 | WPF 现状 | WinUI 3 | 本项目影响 |
|---|---|---|---|
| `INotifyPropertyChanged` | `ImageItem` 用它刷新 `Index`/`Thumbnail` | ✅ 完全一致 | 零改动 |
| `ObservableCollection` | `RangeObservableCollection.ReplaceAll()` 发一次 Reset | ✅ 可用 | 零改动 |
| 绑定扩展 | `{Binding}` | `{x:Bind}`（编译期生成代码，性能更好）或 `{Binding}`（运行时反射） | XAML 要重写 |
| 默认模式 | `{Binding}` = OneWay | **`{x:Bind}` = OneTime**，`{Binding}` = OneWay | ⚠️ 易踩坑：ItemTemplate 里逐帧缩略图回填必须 `Mode=OneWay`，否则不刷新 |
| 类型安全 | 运行时 | `x:Bind` 需在 UserControl/DataTemplate 上声明 `x:DataType` | 新增写法 |
| 多值组合 | `MultiBinding` + Converter | 函数绑定 / VM 计算属性 | 本项目没有 MultiBinding，无影响 |
| MVVM | 手写 VM | CommunityToolkit.Mvvm（`[ObservableProperty]`、`[RelayCommand]`） | 可选，能把 4 个 partial 里的状态机收敛 |
| DI | 无 | 无内置容器，可加 `Microsoft.Extensions.DependencyInjection` | 本项目不需要 |

**关键点**：v1 只提了 `INotifyPropertyChanged`，没提 `x:Bind` 的 OneTime 默认值和 `x:DataType`。迁移列表绑定时这两条最容易造成"数据有了但界面不更新"。

缩略图管线仍是难点：`BitmapImage` 无 `Freeze`、不能后台线程创建；需 `BitmapDecoder` → `SoftwareBitmap`（后台）→ `SoftwareBitmapSource.SetBitmapAsync`（UI 线程），或改用 ImageSharp。这一条 v1 判断正确。

---

## 5. 导航与窗口管理

### 5.1 导航：本项目应当**不引入**

WinUI 3 提供 `Frame.Navigate()` + `Page` + `NavigationView`（Fluent 侧边栏）+ `SystemNavigationManager` 返回导航。但本项目是**单窗口、单页面、无页面切换**的工具型应用 —— 正确做法是直接 `Window.Content = 一个 Grid/UserControl`，不要为了"用 WinUI 特性"硬塞 `NavigationView`，否则平白多一层 Frame、返回栈和生命周期处理。

v1 完全没有讨论导航，这是一个遗漏；补上后的结论是"明确不用"。

### 5.2 窗口管理（v1 覆盖不足）

| 需求 | 本项目 WPF 写法 | WinUI 3 写法 |
|---|---|---|
| 入口 | `StartupUri` | `App.OnLaunched` 中 `new MainWindow(); m_window.Activate()` |
| 保存窗口引用 | `Application.Current.MainWindow` | App 类中自建属性持有 `Window` 实例 |
| 宽高/最小尺寸 | XAML `Width/Height/MinWidth/MinHeight` | XAML 可用；运行期改尺寸用 `AppWindow.Resize` / `ResizeClient` |
| 标题栏图标 | `ApplicationIcon` + `Icon` | `WindowNative.GetWindowHandle` → `Win32Interop.GetWindowIdFromWindow` → `AppWindow.SetIcon` |
| 关闭前确认 | `OnClosing` + `Cancel` | `Window.Closed`（注意：已关闭无法取消，需用 `AppWindow.Closing` 事件做可取消确认） |
| 弹窗定位 | `MessageBox` / `OpenFileDialog` | `ContentDialog` / Picker 需要 `XamlRoot`（从 `window.Content.XamlRoot` 取） |
| 多窗口 | 无 | 支持；各窗口共享同一 UI 线程与事件分发器 |

⚠️ **关窗确认是最容易被改坏的一条**：WPF 的 `OnClosing(CancelEventArgs)` 能阻止关闭；`Window.Closed` 是事后通知。要保留"转换中点关闭先确认"的行为，必须改用 `AppWindow.Closing`（可 `e.Cancel = true`）。v1 只说"OnClosing → Window.Closed"，这是不准确的。

---

## 6. 部署与兼容性

### 6.1 三种部署模式

| 模式 | 前置条件 | 单文件 | 体积 | 适用 |
|---|---|---|---|---|
| MSIX 打包 | 签名 / 商店 / sideload | ❌ | 中 | 上商店、自动更新 |
| 未打包 + 框架依赖 | 用户机器装 Windows App Runtime；`<WindowsPackageType>None</WindowsPackageType>` **自动 bootstrap** | ❌ | 小 | 企业内部分发 |
| 未打包 + 自包含 | 无 | ✅（WinAppSDK ≥1.5，首次启动解压到临时目录） | 大（数十~百 MB） | 绿色分发 |

v1 关于 `PublishSingleFile` 的结论正确，但**遗漏了自动 bootstrap**：未打包框架依赖应用默认自动初始化，不需要手写 `Bootstrap.Initialize()`；只有禁用自动初始化或要自定义错误处理时才需要显式调用。

### 6.2 版本与生命周期（v1 数据已过期）

| 项 | v1（2026-12-14 早些时候） | v2（核对后） |
|---|---|---|
| WinAppSDK 最新稳定 | 2.2（2026-06-09） | **2.7.2（2026-12-08）** |
| 1.8 状态 | 当成可选稳定版 | Maintenance，**2026-09-24 已停止 servicing** |
| 当前生命周期 | 未说明 | 2.0 系列为 Current，补丁一路到 2.7.2，servicing 到 2027-04-29 |
| 项目 .NET 8 | "建议升级，非必须" | 🔴 **.NET 8 支持已于 2026-11 结束**；.NET 10 是 LTS（到 2028-11） |
| 最低 OS | Win10 1809 | 不变；但 Win10 22H2 已结束支持，实际用户应面向 Win11 |

### 6.3 打包链路影响

现有链路 `tools\*.exe;*.dll` → csproj `None` → `publish.ps1` → CI artifact，**在 WinUI 3 下基本可原样保留**。真正要改的是发布形态：单文件从"框架依赖 199 KB exe"变成"自包含大包"或"额外装 Runtime"。

---

## 7. v1 的不准确与遗漏清单

| # | v1 说法 | 修正 | 性质 |
|---|---|---|---|
| 1 | "WinAppSDK 最新 2.2" | **2.7.2**（2026-12-08）；1.8 已停止 servicing | ❌ 过期 |
| 2 | "升 .NET 10 是备选" | .NET 8 已结束支持，**升级是 P0**，与是否迁 WinUI 无关 | ❌ 判断不足 |
| 3 | "1672 行在 MainWindow.xaml.cs，占 73%" | 已拆 4 个 partial；`MainWindow.xaml.cs` 475 行，UI 层共 2005 行（63.8%） | ❌ 事实过期 |
| 4 | "81% 需重写" | 重新计算为 **约 64%**；纯逻辑 400 行已独立成 7 个文件 | ❌ 高估 |
| 5 | "发布包 4.9 MB / libwebp 1.1.0 / vwebp 缺 freeglut" | 已升级 1.6.0 + freeglut.dll，发布包 7.0 MB；这些风险已解除 | ❌ 事实过期 |
| 6 | "SystemParameters → P/Invoke GetSystemMetrics" | 官方映射是 `DisplayArea` / `UISettings`；拖拽阈值仍只能 P/Invoke，需区分说明 | ⚠️ 不完整 |
| 7 | "SystemColors → ThemeResource" | 还应包含 `x:Static` → `x:Bind` 静态属性、`UISettings`；官方 `DynamicResource` → `ThemeResource` 的映射没写清 | ⚠️ 不完整 |
| 8 | "VS 没有 WinUI 3 设计器" | 正确，但**支持 XAML 热重载**；VS Code 新扩展提供 XAML IntelliSense（需 .NET 10） | ⚠️ 遗漏缓解手段 |
| 9 | 未讨论数据绑定细节 | 补：`x:Bind` 默认 OneTime、`x:DataType`、函数绑定、CommunityToolkit.Mvvm、DI | ⚠️ 大遗漏 |
| 10 | 未讨论导航 | 补：`Frame`/`Page`/`NavigationView`；本项目的正确结论是**不要引入** | ⚠️ 大遗漏 |
| 11 | "`OnClosing` → `Window.Closed`" | 可取消的关窗确认要用 **`AppWindow.Closing`**，`Closed` 是事后通知 | ❌ 不准确 |
| 12 | 未提 `XamlControlsResources` | App.xaml 必须加载，否则控件无 Fluent 样式 | ❌ 大遗漏 |
| 13 | 未提窗口图标/尺寸 API | `AppWindow.SetIcon` / `Resize`，`WindowNative.GetWindowHandle` | ⚠️ 遗漏 |
| 14 | 未提自动 bootstrap | `<WindowsPackageType>None</WindowsPackageType>` 默认自动初始化 | ⚠️ 遗漏 |
| 15 | 未展开样式能力 | `BasedOn`/隐式样式/主题字典 ✅；DataTrigger/MultiBinding ❌ 的替代方案 | ⚠️ 遗漏 |
| 16 | 工作流估算 13.5–21 人日 | 修正为 **12–18 人日**（partial 拆分降低了耦合） | ⚠️ 略高估 |

v1 中**判断仍然正确**的部分：`MessageBox` 无第一方对应、`AdornerLayer` 无等效、GridView 视图模式缺失、BitmapImage 线程亲和、`PublishSingleFile` 仅限未打包+自包含、测试项目必须改引用 core 库、官方"不必迁移"的立场。

---

## 8. 更清晰的结论与建议

### 8.1 结论

1. **先解 .NET 8 EOL**：把 `TargetFramework` 升到 `net10.0-windows`。这是唯一一条无论走哪条路都必须做的事，且风险最低（逻辑层零改动、现有 70 个测试可作回归网）。
2. **不要为这个应用迁 WinUI 3**。它缺少能让 WinUI 3 发挥价值的特征：无导航、无复杂控件、无第三方 UI 库、无商店分发、无 Fluent 视觉诉求。迁移换来的只有"新框架"，代价是 ~2000 行 UI 重写 + 发布形态变化 + 体积暴涨。
3. **如果确实要现代化观感**：走路径 ②（保留 WPF + 升 .NET 10 + Fluent 风格主题 / WPF-UI），1–2 人日可见效果；再按需加 Windows App SDK 的 Mica / 通知能力，不动 UI 栈。
4. **如果产品明确要求 WinUI 3**：按 `抽 core → 骨架 → 列表/缩略图 → 业务链路 → 拖拽 → 打磨/发布` 推进，12–18 人日；把"同输入生成字节一致的 webp"作为硬门槛。

### 8.2 优化建议（不依赖是否迁移）

| 优先级 | 建议 | 收益 |
|---|---|---|
| P0 | `net8.0-windows` → `net10.0-windows`，CI `setup-dotnet` 同步改 10.0.x | 解除 EOL 风险，LTS 到 2028-11 |
| P0 | 把 7 个纯逻辑文件抽成 `webptool.core` 类库，测试改引用它 | 无论将来走 WPF 还是 WinUI，逻辑都不用再动；当前 70 个测试变成跨框架回归网 |
| P1 | 删掉 8 个零引用 exe（发布包 7.0 MB → ~2.4 MB） | 体积减 66% |
| P1 | 补 `THIRD-PARTY-NOTICES.md`（libwebp BSD-3） | 许可合规；仓库目前无 LICENSE |
| P2 | 用 `CommunityToolkit.Mvvm` 收敛 4 个 partial 中的 `isBusy`/`isStarting`/`cancelRequested` 状态机 | 为任何 UI 改造降低风险 |
| P2 | 若迁 WinUI，缩略图统一用 ImageSharp（顺带补上目前缺失的 `.webp` 缩略图） | 消除跨线程 ImageSource 问题 |
| P2 | VS 2026 新建 WinUI 项目时考虑 `.slnx`（XML 解决方案） | 本项目刚踩过 `.sln` 空行导致打不开的坑 |

### 8.3 验证标准（若最终迁移）

1. 70 个既有测试全部通过且不再引用 UI 项目
2. 同输入、同 libwebp 1.6.0 → 产物字节一致（有损路径已实测一致；无损路径升级后有 +206 B 差异，需重建基线）
3. 拖拽排序 12 条交互清单逐条通过；`AppWindow.Closing` 能取消关闭
4. `XamlRoot` 可用：ContentDialog / FileOpenPicker / FolderPicker 都能弹出
5. 未打包自包含产物在干净 Win10 1809 与 Win11 上均可启动；记录体积与冷启动
6. 深浅主题切换后列表、状态栏、缩略图占位色仍可读

---

## 参考来源

- Microsoft Learn：《选择迁移路径》《将 WPF 应用模式迁移到 WinUI 3》《Windows App SDK 版本与通道》《Windows App SDK 2.7.2 发布说明》《数据绑定》《管理应用窗口》《XamlControlsResources 类》《分发未打包的 WinUI 3 应用》
- .NET 官方支持策略页（.NET 8 支持至 2026-11；.NET 10 LTS 至 2028-11）
- 本地实测：`45034f8`，3142 行代码，70 个测试，发布包 7.0 MB
