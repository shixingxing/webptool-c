# .NET LTS 升级方案评估：`net8.0-windows` → `net10.0-windows`

> 评估基线：`45034f8`。评估方式：**临时副本实测**（未改动仓库代码），SDK 11.0.101 / WindowsDesktop.App.Ref 10.0.16。
> 评估日期：2026-12-14。

---

## 0. 结论先行

| 判定 | 结论 |
|---|---|
| 可行性 | ✅ **可行且低风险**。临时副本实测：build 0 警告 0 错误、70/70 测试通过、publish 成功、发布版启动正常 |
| 目标版本 | ✅ **`net10.0-windows`（LTS，支持至 2028-11-14）**。不要选 `net11.0-windows` —— 11 是 STS，只有两年支持期 |
| 紧迫性 | 🔴 **必须做**：.NET 8 的 LTS 支持已于 **2026-11-10** 结束，项目现在跑在 EOL 运行时上 |
| 工作量 | **0.5–1 人日**（2 个 csproj 各 1 行 + CI 2 处 + README/publish.ps1 文案 + 回归） |
| 可回滚性 | ✅ 极好：改回 TFM 并 `dotnet restore` 即可，无数据/格式迁移 |
| vs WinUI 3 迁移 | 升级 .NET 是**前置且独立**的动作，与是否换 UI 框架无关；应在任何 UI 决策之前完成 |

**一句话**：这是目前投入产出比最高的一项改动 —— 一行 TFM 换两年半官方支持，实测零代码不兼容。

---

## 1. 为什么要升，以及为什么是 10 而不是 11

| 版本 | 类型 | 发布时间 | 支持结束 | 当前状态 |
|---|---|---|---|---|
| .NET 8 | LTS | 2023-11-14 | **2026-11-10** | ❌ 已结束支持 |
| .NET 9 | STS | 2024-11-12 | 2026-11-10 | ❌ 已结束支持 |
| **.NET 10** | **LTS** | 2025-11-11 | **2028-11-14** | ✅ Active，推荐 |
| .NET 11 | STS | 2026-11-10 | 2028-11-14 | ✅ Active，但非 LTS，新项目不优先 |

本机运行时已经齐备：`Microsoft.WindowsDesktop.App 10.0.16` 与 8.0.34、11.0.1 并存；目标包 `Microsoft.WindowsDesktop.App.Ref/10.0.16` 已安装。所以升级不需要先装东西。

---

## 2. 实测记录（临时副本，`F:/work/net10-probe`，已清理）

| 验证项 | net8 基线 | net10 实测 | 结论 |
|---|---|---|---|
| `dotnet build -c Release` | 0 警告 / 0 错误 | **0 警告 / 0 错误** | ✅ |
| `dotnet test --no-build` | 70/70 通过 | **70/70 通过**（v10.0 测试主机） | ✅ |
| `dotnet publish -r win-x64 --self-contained false -p:PublishSingleFile=true` | 成功 | **成功** | ✅ |
| 发布目录文件数 | 13（12 exe + 1 dll） | 13 | ✅ |
| `webptool.exe` 体积 | 206,922 B | **330,919 B**（+60%） | ⚠️ 可接受 |
| `release` 总体积 | 7.0 MB | **7.1 MB** | ✅ tools 占大头，几乎无感 |
| 发布版启动 | 标题/Responding 正常 | **标题/Responding 正常** | ✅ |
| `DynamicResource` 那条 XAML | 正常 | **未崩溃** | ✅ 详见 §3 |

> 说明：实测使用本机唯一的 SDK 11.0.101（SDK 11 可 target net10）。CI 应显式固定 `10.0.x`，避免与本地环境漂移。

---

## 3. .NET 10 破坏性变更逐条核对

官方 `.NET 10 breaking changes` 中和本项目相关的条目：

| 变更 | 类型 | 本项目是否命中 | 说明 |
|---|---|---|---|
| WPF：不允许空 `Grid.ColumnDefinitions` / `RowDefinitions`（MC3063） | 源不兼容 | ❌ 未命中 | `MainWindow.xaml` 有 5 个 `RowDefinition` + 5 个 `ColumnDefinition`，无空定义 |
| WPF：`DynamicResource` 类型不匹配现在会崩溃 | 源不兼容 + 行为变更 | ❌ 未命中 | 唯一用法是 `Background="{DynamicResource {x:Static SystemColors.ControlLightBrushKey}}"`，Brush→Brush 类型匹配；发布版启动实测正常 |
| Interop：单文件应用不再在 exe 目录查找本机库 | 行为变更 | ❌ 未命中 | 本项目无 `DllImport`；`img2webp` 等是**子进程**按绝对路径启动，`freeglut.dll` 由 `vwebp.exe` 自己加载，均不经过主 exe 的本机库解析 |
| NuGet：无版本的 `PackageReference` 报错 | 行为变更 | ❌ 未命中 | xunit 2.9.2 / Test.Sdk 17.11.1 / xunit.runner.visualstudio 2.8.2 均有版本 |
| WPF+WinForms 并存需消除 `MenuItem`/`ContextMenu` 歧义 | 源不兼容 | ❌ 未命中 | 只引用 WPF |
| SDK：`dotnet new sln` 默认生成 `.slnx` | 行为变更 | ⚠️ 仅影响新建 | 现有 `.sln` 刚修好格式，继续用即可；将来新建项目可用 `.slnx` |
| `BufferedStream.WriteByte` 不再隐式刷新、MailAddress 严格校验、System.Linq.AsyncEnumerable 等 | 各类 | ❌ 未命中 | 项目不调用这些 API |

---

## 4. 受影响文件与具体改动

| 文件 | 改动 | 行数 |
|---|---|---:|
| `webptool/webptool.csproj` | `<TargetFramework>net8.0-windows</TargetFramework>` → `net10.0-windows` | 1 |
| `webptool.tests/webptool.tests.csproj` | 同上 | 1 |
| `.github/workflows/build.yml` | 两处 `dotnet-version: '8.0.x'` → `'10.0.x'`（`test` 与 `publish` job） | 2 |
| `README.md` | L33 ".NET 8 SDK / net8.0-windows" → ".NET 10 SDK / net10.0-windows"；L56 ".NET 8 桌面运行时" → ".NET 10 桌面运行时"，下载链接更新 | 2 |
| `publish.ps1` | L7 注释 "# 依赖：.NET 8 SDK" → ".NET 10 SDK" | 1 |

**不需要改**：`.sln`、`MainWindow.xaml`、任何 `.cs`、`WebpArgsTests` 等 70 个用例、tools 二进制、`tools/libwebp.version`。

改动后第一步必须 `dotnet restore`（TFM 变化会让旧 `project.assets.json` 失效，报 NETSDK1005 —— 我在这次评估里就踩到过）。

---

## 5. 部署影响

| 项 | 现状（net8） | 升级后（net10） |
|---|---|---|
| 用户前置条件 | .NET 8 桌面运行时 | **.NET 10 桌面运行时**（Windows 会提示下载） |
| `webptool.exe` | 206,922 B | **330,919 B**（单文件引导代码变大） |
| 发布包总量 | 7.0 MB | 7.1 MB |
| `tools/*.exe` + `freeglut.dll` | 13 个文件 | 不变 |
| `-SelfContained` 选项 | 可用 | 仍可用（不想让用户装运行时就用它，体积显著增加） |
| CI artifact 名称 | `webptool-win-x64` | 可保持不变，也可加版本号区分 |

建议 README 里把运行时要求写清，并在发布说明中注明"首次运行若无 .NET 10 桌面运行时，系统会自动提示安装"。

---

## 6. 风险与缓解

| # | 风险 | 概率 | 缓解 |
|---|---|---|---|
| R1 | 用户机器只有 .NET 8 运行时，升级后打不开 | 中 | README 明确前置条件；提供 `-SelfContained` 包作为备选；Windows 本身会弹出下载引导 |
| R2 | CI 仍用 `setup-dotnet 8.0.x`，无法构建 net10（NETSDK1045 / 目标包缺失） | 高（若漏改） | 两个 job 的 `dotnet-version` 一起改；本地实测 SDK 11 能编，但 CI 必须对齐 10.0.x |
| R3 | WPF 渲染差异（字体/Fluent 样式）导致观感变化 | 低 | 实测启动正常；GUI 交互按 12 条清单人工过一遍。可借机启用 .NET 10 新增的 Fluent 样式 |
| R4 | 第三方 NuGet 在 net10 下不兼容 | 低 | xunit 三件套实测通过；项目只有这 3 个包 |
| R5 | 本地 `obj/project.assets.json` 残留 net8 资产 → NETSDK1005 | 高（若漏 restore） | 改完 TFM 立即 `dotnet restore`，CI 默认会 restore |

---

## 7. 执行步骤与验证标准

| 阶段 | 动作 | 时间 | 完成标准 |
|---|---|---|---|
| 1 改 TFM | 两个 csproj 各改 1 行 → `dotnet restore` → `dotnet build` → `dotnet test` | 5 min | 0 警告 0 错误；70/70 |
| 2 同步工具链 | CI `setup-dotnet` ×2、README ×2、publish.ps1 ×1 | 5 min | grep 全仓无 "8.0.x" / ".NET 8" 残留 |
| 3 发布验证 | `dotnet publish` → 检查 13 个文件 → 启动冒烟 | 10 min | 标题正常、Responding、工具版本 1.6.0 |
| 4 人工回归 | 12 条交互清单（拖拽排序、右键、取消、关窗确认等） | 15–20 min | 逐条通过 |
| 5 可选清理 | 若有用户反馈运行时问题，补 `-SelfContained` 发布分支 | 按需 | — |

**回滚**：改回两个 TFM → `dotnet restore` → 重新发布；无需处理任何数据或配置迁移。

---

## 8. 顺带收益：不用换 WinUI 也能现代化

.NET 10 的 WPF 本身获得了实质改进：

- **Fluent 样式覆盖扩大**：新增 `GridView`、`Label`、`TextBox`、`DatePicker`、`GridSplitter`、`GroupBox`、`Hyperlink`、`NavigationWindow`、`RichTextBox` 等控件的 Fluent 样式，并修复 Expander 动画与高对比度崩溃。
- **性能**：字体集合加载器改为托管代码，XAML 解析、动态资源、像素格式转换、文件对话框分配均有优化。

这正好补强了上一份 WinUI 3 分析的结论：**想要更现代的观感，升 .NET 10 + WPF Fluent 样式就够了，不必换 UI 框架**。

---

## 9. 最终建议

1. **立即执行本次升级**（0.5–1 人日），作为所有后续动作的前置条件。
2. 升级后先做一次发布与人工回归，确认无误再决定是否投入 WinUI 3 或其他 UI 改造。
3. 若还要继续优化，下一优先级是：抽 `webptool.core`（1 天）→ 裁剪 8 个未用 exe（体积 7.1 MB → 2.5 MB）→ 补 BSD-3 许可声明。

本次评估**未改动仓库代码**，临时副本已删除；仓库 `obj/` 资产已恢复为 net8 状态，`dotnet build` 仍为 0 警告 0 错误。

---

## 附：本次实测的命令（可复现）

```bash
# 1) 临时副本里改两个 csproj 的 TargetFramework 为 net10.0-windows
dotnet build webptool.sln -c Release
dotnet test webptool.tests/webptool.tests.csproj -c Release --no-build
dotnet publish webptool/webptool.csproj -c Release -r win-x64 \
  --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o release-net10
```

注意：直接用 `-p:TargetFramework=net10.0-windows` 覆盖而不改 csproj 会在测试项目的 `ProjectReference` 上产生 TFM 不一致（`NETSDK1005`），必须实际修改两个 csproj 才可靠。
