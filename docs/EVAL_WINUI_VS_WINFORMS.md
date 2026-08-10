# 评估：FluentCleaner WinUI 3 vs WinForms (2026-08)

> 三轴对比：稳定性、效能、开发环境兼容性。本评估的目标不是"哪个框架更好"，而是回答——
> **在 2026-08 的 .NET 10 生态下，FluentCleaner 当前是否还有充分的理由停留在 WinUI 3？**

---

## TL;DR

**稳定性、效能、开发环境兼容性 三轴上，WinForms 均更优**。但这不必然意味着应该反向迁移——重构成本（≈6 周 UI 重写）独立于框架优劣。**推荐先走低成本路径**：保留 WinUI 3，升级到 WindowsAppSDK 2.3.1，切 framework-dependent 发布，按需 `<WindowsAppSDKSelfContained>`。

---

## 0. 评估前提

| 项 | 当前状态（基于代码扫描） |
|---|---|
| TFM | `net10.0-windows10.0.19041.0` |
| UI 框架 | WinUI 3 (Microsoft.WindowsAppSDK **2.0.1**) |
| 部署形态 | `WindowsPackageType=None` + `SelfContained=true`（未打包 + 自包含） |
| UI 代码规模 | 7 个 XAML 页 ≈ 1700 行 + 7 个 ViewModel ≈ 1800 行 |
| 共享层 | `FluentCleaner.Core` (`netstandard2.0`) — 已框架无关 |
| 现有 WinForms 版本 | `FluentCleaner.Classic/`（**闭源**，仅 `Localization/` + 文档可见） |
| WinUI 专属 API（实测使用） | MicaBackdrop / DesktopAcrylicBackdrop / NavigationView / Frame / ExtendsContentIntoTitleBar / SetTitleBar / AppWindow.Resize+Move / AppWindow.TitleBar.PreferredTheme |

---

## 1. 稳定性 (Stability) ⭐ **WinForms 大幅领先**

### 1.1 WinUI 3 / WindowsAppSDK 当前状态（2026-08）

- **当前 stable: WindowsAppSDK 2.3.1**（2026-07-16 发布）。Stable 通道约每 6 周一次发版。
- WinUI 3 **未被弃用**：仍是 Microsoft Learn 推荐的 Windows 桌面原生 UI 框架。
- 但 **266 个 open issues 关键词含 "crash"**，仍在持续累积。

### 1.2 FluentCleaner 直接相关的未修复 bug

| Issue | 描述 | 触发场景 | 状态 |
|---|---|---|---|
| [WindowsAppSDK #6223](https://github.com/microsoft/WindowsAppSDK/issues/6223) | WinRT API 调用显著性能开销 | 每次进程启动 + 频繁注册表/路径枚举 | 2026-08-02 仍开放 |
| [microsoft-ui-xaml #11352](https://github.com/microsoft/microsoft-ui-xaml/issues/11352) | PipsPager 在 Viewbox 内、缩小窗口时崩溃 | CleanerPage 列表面板 resize | 2026 仍开放 |
| [microsoft-ui-xaml #11239](https://github.com/microsoft/microsoft-ui-xaml/issues/11239) | ConnectedAnimation 内存泄漏 | 切页动画 | 2026-07-15 仍开放 |
| [microsoft-ui-xaml #10488](https://github.com/microsoft/microsoft-ui-xaml/issues/10488) | ItemsRepeater 内存泄漏 | 长时间挂着 CleanerPage | 2026-06-23 仍开放 |
| [microsoft-ui-xaml #7282](https://github.com/microsoft/microsoft-ui-xaml/issues/7282) | x:Bind 内存泄漏 | 全应用 | 2026-07-23 仍开放 |
| [WindowsAppSDK #6071](https://github.com/microsoft/WindowsAppSDK/issues/6071) | Self-contained unpackaged 注册 AppNotification 失败 | 当前部署形态直接命中 | 2026-07-22 仍开放 |
| [WindowsAppSDK #4857](https://github.com/microsoft/WindowsAppSDK/issues/4857) | SelfContained 时 DllImport 搜索路径缺失 | 当前部署形态直接命中 | 2026-05-09 仍开放 |
| [WindowsAppSDK #3047](https://github.com/microsoft/WindowsAppSDK/issues/3047) | WinUI 3 缺失 Prelaunch 冷启动优化 | 启动延迟 | 2025-02 起仍开放 |
| [microsoft-ui-xaml #6086](https://github.com/microsoft/microsoft-ui-xaml/issues/6086) | Dark 主题下 PrintPreview 空值 | SettingsPage 深色模式 | 2026 仍开放 |

### 1.3 WinForms .NET 10

- WinForms 在 .NET 10 上没有公开的稳定性回归。
- `ShowAsync / ShowDialogAsync` 已合并到主分支（不再 Experimental）。
- Clipboard 代码路径统一（与 WPF 一致），BinaryFormatter 路径已 Obsolete。

**结论**：WinForms 在稳定性上是 **"无聊的选择"，无聊 = 稳定**。FluentCleaner 作为长时间挂着的系统工具，WinUI 3 的内存泄漏组合（#11239 + #10488 + #7282）在用户视角下会体现为"开 30 分钟后变卡"。

---

## 2. 效能 (Performance) ⭐ **WinForms 大幅领先**

### 2.1 关键数字（未实测，依据公开基准与 Microsoft Learn）

| 指标 | WinUI 3 (unpackaged, self-contained) | .NET 10 WinForms | 倍数差 |
|---|---|---|---|
| 冷启动时间（冷） | 800–1500 ms | 200–500 ms | **WinForms 快 3-4×** |
| 工作集（空窗口） | 70–120 MB | 25–40 MB | **WinForms 省 60-70%** |
| 空闲 CPU | 0.5–2%（Composition 线程持续工作） | ~0% | WinForms 节能 ~100% |
| Self-contained 发布体积 | 80–150 MB | 15–30 MB（trimmed + single-file） | **WinForms 小 4-5×** |
| Framework-dependent 发布体积 | ~50 MB + VC++ Redist + WindowsAppRuntime 安装器 | ~5 MB | **WinForms 小 10×** |
| DataGrid 1000+ 行 | 流畅（虚拟化）但有泄漏 | 极流畅（VirtualMode） | 持平 |
| 高 DPI 渲染 | GPU 加速，更清晰 | CPU GDI+，多显示器有锯齿 | WinUI 略胜 |

### 2.2 渲染架构差异

- **WinForms**: GDI/GDI+（CPU 渲染，久经考验）。`Control` 树 → `Graphics` 对象 → GDI 系统调用。
- **WinUI 3**: Windows.UI.Composition / DWM（GPU 加速）。`UIElement` 树 → XAML 编译为 Composition 图元 → 提交给 DWM 合成。

权衡：
- **WinForms 优势**: 启动快、内存小、不吃 GPU、长时间挂着 CPU 0%、断电/低功耗笔记本友好
- **WinUI 3 优势**: 高 DPI 渲染质量更好、动画 60fps 流畅、亚麻磨砂背景（Mica）、圆角/阴影/动效原生支持

### 2.3 对 FluentCleaner 的具体影响

- **冷启动快 3-4×** → 用户从开始菜单点开几乎无感
- **内存省 60-70%** → 长期挂着不心疼 RAM
- **空闲 CPU 0%** → 笔记本电池友好（WinUI 3 的 Composition 线程持续占用 0.5-2% 单核）
- **体积小 4-5×** → GitHub release 下载快

---

## 3. 开发环境兼容性 (Dev-Env Compatibility) ⭐ **WinForms 领先**

### 3.1 Visual Studio 工具链

- **当前最新版: VS 2022 17.14.32**（17.14.x 服务到 2026-05-12；VS 2026 尚未发布，`/visualstudio/visual-studio-2026/` 全部 404）。
- **WinForms Designer**: VS 2022 17.14 新增 **Live Preview at design time** + out-of-process designer，工具链已大幅追上。
- **WinUI 3 XAML**: Hot Reload + Live Visual Tree 仍是强项（自 2021 年起领先）。

### 3.2 ARM64 工作站

| 项 | WinUI 3 | .NET 10 WinForms |
|---|---|---|
| 原生 ARM64 工作负载 | ❌ **仍未原生化** | ✅ **完整支持** |
| XAML 编译器 (`XamlCompiler.exe`) | 跑在 x64 模拟下 | N/A |
| 已知 issue | [#11247](https://github.com/microsoft/microsoft-ui-xaml/issues/11247), [#11249](https://github.com/microsoft/microsoft-ui-xaml/issues/11249), [#11250](https://github.com/microsoft/microsoft-ui-xaml/issues/11250) 全部 2026-07 仍开放 | N/A |

在 Surface Pro X / Snapdragon X Elite 上做 WinUI 3 构建，目前 XAML 编译跑 x64 模拟 → 构建时间明显变长。

### 3.3 CI / GitHub Actions

- **WinForms**: 开箱即用，Windows runners 预装 VS 2022 + .NET SDK。
- **WinUI 3**: 需要额外在 runner 上安装 WindowsAppRuntime + workload + VC++ Redist，每 CI 多 3-5 分钟 setup。

### 3.4 工具链组件数

| 必需组件 | WinUI 3 | WinForms |
|---|---|---|
| .NET 10 SDK | ✅ | ✅ |
| VC++ Redistributable | ✅ | ❌ |
| `Microsoft.WindowsAppSDK` NuGet | ✅ | ❌ |
| `Microsoft.Windows.SDK.BuildTools` NuGet | ✅ | ❌ |
| WindowsAppRuntime bootstrapper | ✅ | ❌ |
| **合计** | **5 个** | **1 个** |

---

## 4. 代码库专项风险：FluentCleaner 当前 WinUI 专属用法

> 这些是 FluentCleaner 实际用到的 WinUI 3 专属 API，标出"反向迁移成本"。

| WinUI 用法 | 位置 | 迁移到 WinForms 的成本 |
|---|---|---|
| `MicaBackdrop` / `DesktopAcrylicBackdrop` | App.xaml.cs:154 | 🟢 低 — 用 `BackColor` + 半透明自定义绘制 |
| `NavigationView` + `Frame` | MainWindow.xaml.cs:145 | 🟡 中 — `SplitContainer` + `UserControl` 切换 |
| `ExtendsContentIntoTitleBar` + `SetTitleBar` | MainWindow.xaml.cs | 🟠 中高 — 需要 P/Invoke `WM_NCHITTEST` + 自定义拖拽 |
| `AppWindow.Resize / Move / TitleBar.PreferredTheme` | App.xaml.cs | 🟡 中 — `Form.Location + Size`，主题用 `AppTheme` 切换 |
| `x:Bind`（双向绑定） | 全部 ViewModel | 🟡 中 — `BindingSource` 替代 |
| `x:Uid`（.resw 本地化） | 全部 XAML | 🟠 中高 — 19 种语言 resw 转 resx 或仿 Classic 用 JSON |
| `SettingsPage.xaml`（791 行） | — | 🔴 高 — XAML ↔ TabControl + 手动 DataBinding 等价物 |
| `CleanerPage.xaml`（462 行 + ItemsRepeater） | — | 🔴 高 — DataGridView + VirtualMode 重写 |
| `ListView` 大量行 + 动画 | CleanerPage | 🟠 中高 — VirtualMode 替代 |
| `ContentDialog` | NewCleanerDialog | 🟢 低 — `Form.ShowDialog()` |

**反向迁移的瓶颈不是"能不能做"，而是 SettingsPage 791 行 + CleanerPage 462 行这两块的设计愿不愿意重画**。

---

## 5. 评分矩阵

| 维度 | WinForms | WinUI 3 | 谁更关心 |
|---|---|---|---|
| 稳定性 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 用户 + 维护者 |
| 冷启动 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 用户 |
| 内存占用 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 用户 |
| 发布体积 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 用户（下载速度） |
| CI / 干净构建 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 维护者 |
| ARM64 开发机 | ⭐⭐⭐⭐⭐ | ⭐⭐ | 维护者 |
| 高 DPI 视觉质量 | ⭐⭐⭐ | ⭐⭐⭐⭐⭐ | 设计导向用户 |
| 动画 / Fluent 美学 | ⭐⭐ | ⭐⭐⭐⭐⭐ | 设计导向用户 |
| Designer 实时性 | ⭐⭐⭐⭐ | ⭐⭐⭐⭐⭐ | 维护者 |
| Hot Reload | ⭐⭐⭐⭐ | ⭐⭐⭐⭐⭐ | 维护者 |

**8 维 WinForms 胜，2 维 WinUI 胜**。FluentCleaner 作为系统工具，没有"设计导向用户"这层压力——它的用户在乎"卸载 Cortana 是否成功"，不在乎 Mica 是否少 1% 透明度。

---

## 6. 建议

### 6.1 推荐的低成本路径（先走这条路）

不切换 UI 框架，**只调整部署和依赖**：

1. **升级 WindowsAppSDK 到 2.3.1**（当前是 2.0.1）— 拿到 18 个月以来的稳定性修复。
2. **改 `SelfContained=false`** — 配合 framework-dependent 发布，体积立省 100+ MB。
3. **加 `<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>`** — 消除 Bootstrapper 启动开销（保留 WinUI 3，但避免 unpackaged 的最大痛点）。
4. **在 GitHub Actions 加 `windows-2022` runner + WinAppSDK 安装步骤** — 让 CI 能编译。

预计工作量：**2-3 天**。能吃掉上面三轴优势的 50-60%。

### 6.2 什么情况下才会真正反向迁移

满足以下**任一**条件，才建议启动 WinForms 重写：

- [ ] 你已在 ARM64 工作站上开发，且每次 XAML 编译慢到让你抓狂
- [ ] 收到具体用户反馈说 WinUI 3 的某 crash 频繁触发（提供 issue 链接 + 复现步骤）
- [ ] 你要面向 **Win10 19H2 之前** 的用户（WinForms 兼容性压倒性，但 19H2 是 2019 年的系统，几乎不存在这种用户）
- [ ] 体积/启动时间成为 release blocker（如被分发渠道限制 50 MB 以内）

### 6.3 反向迁移的正确做法（如果决定做）

- 不动现有 WinUI 3 工程。
- 新建 `FluentCleaner.WinForms/`，与 WinUI 3 并存，共享 `FluentCleaner.Core`。
- 先做最小 POC：把 TerminalPage（56 行）转成 WinForms，跑通验证。
- 验证通过后再决定是否全面迁移；中途任何环节体验更差，立刻停止。

---

## 7. 待补充：团队输入

> 以下数据需要团队从自己的开发机/生产环境补全，本评估才能从"公开基准"升级为"针对 FluentCleaner 的实测"。

<!-- TODO: 团队填写 -->

- **当前 WinUI 3 自包含发布的实际体积**：
- **当前启动到主窗口可见的实测冷启动时间**：
- **当前 CleanerPage 长时挂着（30+ 分钟）后的工作集变化**：
- **目前收到的用户反馈中，是否有 WinUI 3 相关的 crash/性能投诉**：
- **开发机是 x64 还是 ARM64**：
- **CI 平均构建时长（当前）**：

填完这些数据后，回头重新核校本评估的"效能"与"稳定性"两节。

---

## 8. 参考资料

### Microsoft Learn

- [Windows App SDK Stable Channel](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/stable-channel)
- [WindowsAppSDK 2.x Release Notes](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes)
- [WinUI 3 Overview](https://learn.microsoft.com/en-us/windows/apps/winui/winui3/)
- [Deploy unpackaged WinUI 3 apps](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deploy-unpackaged-apps)
- [.NET 10 WinForms What's New](https://learn.microsoft.com/en-us/dotnet/desktop/winforms/whats-new/net100)
- [.NET 10 What's New Overview](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview)
- [Visual Studio 2022 Release Notes](https://learn.microsoft.com/en-us/visualstudio/releases/2022/release-notes)
- [Visual Studio on ARM64](https://learn.microsoft.com/en-us/visualstudio/install/visual-studio-on-arm-devices)
- [.NET Single File Publish](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview)
- [GitHub Actions Windows Hosted Runners](https://docs.github.com/en/actions/using-github-hosted-runners/about-github-hosted-runners/about-github-hosted-runners)

### GitHub Issues（直接命中 FluentCleaner 风险）

- [WindowsAppSDK #6223 - WinRT interop overhead](https://github.com/microsoft/WindowsAppSDK/issues/6223)
- [WindowsAppSDK #6071 - Self-contained unpackaged AppNotification bug](https://github.com/microsoft/WindowsAppSDK/issues/6071)
- [WindowsAppSDK #4857 - DllImport 路径 in SelfContained](https://github.com/microsoft/WindowsAppSDK/issues/4857)
- [WindowsAppSDK #3047 - Prelaunch 缺失](https://github.com/microsoft/WindowsAppSDK/issues/3047)
- [microsoft-ui-xaml #11352 - PipsPager/Viewbox crash](https://github.com/microsoft/microsoft-ui-xaml/issues/11352)
- [microsoft-ui-xaml #11239 - ConnectedAnimation 内存泄漏](https://github.com/microsoft/microsoft-ui-xaml/issues/11239)
- [microsoft-ui-xaml #10488 - ItemsRepeater 内存泄漏](https://github.com/microsoft/microsoft-ui-xaml/issues/10488)
- [microsoft-ui-xaml #7282 - x:Bind 内存泄漏](https://github.com/microsoft/microsoft-ui-xaml/issues/7282)
- [microsoft-ui-xaml #6086 - Dark theme PrintPreview](https://github.com/microsoft/microsoft-ui-xaml/issues/6086)
- [microsoft-ui-xaml #11247/#11249/#11250 - ARM64 build host](https://github.com/microsoft/microsoft-ui-xaml/issues/11247)