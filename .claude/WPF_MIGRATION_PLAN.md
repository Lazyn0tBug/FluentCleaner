# FluentCleaner: WinUI 3 → WPF 迁移规划

**日期:** 2026-08-10
**分支:** 待创建 `feature/wpf-ui`(从 `main` 拉出)
**目标:** 将 UI 层从 Windows App SDK / WinUI 3 切换到 WPF (.NET 10)

---

## 1. 现状分析 (代码库体检)

### 1.1 项目拓扑

| 项目 | TFM | 角色 | 状态 |
|---|---|---|---|
| `FluentCleaner/` | `net10.0-windows10.0.19041.0` | **当前主 UI**(WinUI 3) | **要被替换** |
| `FluentCleaner.Core/` | `netstandard2.0` | 共享业务逻辑 | **保留**(只 link 部分 Models/Services) |
| `FluentCleaner.Classic/` | n/a | 闭源 WinForms 变体 | 仅占位,无源码,**不动** |
| `FluentCleaner.WinForms/` | — | 孤儿目录,无 .csproj | 顺便清理 |
| `tests/` | — | Benchmarks + WinForms.Tests | 保留 |

### 1.2 UI 体量

| 文件 | 行数 | 备注 |
|---|---|---|
| `App.xaml` / `App.xaml.cs` | ~175 / 153 | Mica/Acrylic、自定义 TitleBar、主题切换、异常日志 |
| `MainWindow.xaml` / `.cs` | ~287 / 144 | NavigationView、AutoSuggestBox、捐赠提示 |
| `Views/SettingsPage.xaml` / `.cs` | 792 / 399 | 最大页,InfoBar + DropDownButton |
| `Views/CleanerPage.xaml` / `.cs` | 462 / 299 | 双卡片布局,核心清理 UI |
| `Views/CustomPage.xaml` / `.cs` | 144 / 386 | 自定义规则管理 |
| `Views/TerminalPage.xaml` / `.cs` | 57 / 41 | 最简单 |
| `Views/NewCleanerDialog.xaml` / `.cs` | 58 / ? | 对话框 |
| `Views/RuleLabWindow.xaml` / `.cs` | 68 / ? | 窗口 |
| `ViewModels/*`(7 个) | 762 (主 VM) | `CommunityToolkit.Mvvm` 标注 |
| `Services/*`(8 个) | — | 含 `ResourceService`(语言) |
| `Converters/Converters.cs` | 27 | 简单转换器 |

### 1.3 WinUI 3 特有依赖(迁移时需替换)

| WinUI 3 用法 | WPF 替代 |
|---|---|
| `Microsoft.WindowsAppSDK` 2.0.1 | 不需要任何 UI SDK |
| `NavigationView` | 自绘 `ItemsControl` + `Frame`,或 `MahApps.Metro` |
| `InfoBar` | 自定义 `ContentControl`,或 `MaterialDesign` |
| `AutoSuggestBox` | `TextBox` + `Popup` + `ListBox`,或 `MahApps.Metro` |
| `MicaBackdrop` / `DesktopAcrylicBackdrop` | **WPF 无原生支持**;可降级为纯色背景或用 `DwmSetWindowAttribute`(Win32) |
| `ExtendsContentIntoTitleBar` + `AppTitleBar` | `WindowChrome`(System.Windows.Shell) |
| `x:Bind` 编译绑定 | `Binding` + `INotifyPropertyChanged` |
| `x:Uid` + `.resw`(WinAppSDK PRI) | `.resx`(标准 .NET) 或继续用 `.resw` + 自写 ResourceManager |
| `ElementTheme`(Light/Dark) | `ThemeInfo` + `ThemeDictionary` |
| `ThemeResource` | `DynamicResource` |
| `AppWindow.Resize/Move` | `Window.Width/Height/Left/Top`(更简单) |
| `CommunityToolkit.Mvvm` 8.4.2 | ✅ **完全兼容,可直接复用** |

### 1.4 利好

- 业务逻辑(`FluentCleaner.Core`)已经是独立的 `netstandard2.0` 库,UI 不污染。
- ViewModel 层用 MVVM Toolkit,与 UI 框架无关,迁移后**直接复用**。
- `ResourceService` 是个静态包装,只调用 `ResourceLoader`;WPF 版本只需替换底层。
- 自包含发布(`SelfContained`)WPF 也支持,x64 + ARM64 双架构无障碍。

---

## 2. 风险与权衡

| 风险 | 严重度 | 缓解 |
|---|---|---|
| **视觉降级**:Mica/Acrylic 在 WPF 上无法原生复现 | 中 | 用扁平主题 + 圆角阴影接近 Fluent 观感;或调 `DwmSetWindowAttribute`(Win32 P/Invoke) |
| **`x:Bind` 重写为 `Binding`**:工作量大 | 中 | MVVM Toolkit 已用 `[ObservableProperty]`,WPF 直接 `DataContext` 绑定 |
| **`.resw` 本地化机制**:WPF 默认不用 .resw | 中 | 改用 `.resx`(标准),或保留 .resw + 自写 loader |
| **测试断裂**:WinForms 测试可能依赖 UI 类型 | 低 | 测试目前只引用 `FluentCleaner.WinForms.Tests`,与主 UI 解耦 |
| **`Microsoft.Windows.Globalization`**:WinAppSDK 提供,WPF 没有 | 中 | 用 `System.Globalization` + `CultureInfo.CurrentUICulture` |
| **依赖 Core 的 link 而非 reference**:Core 复制了多个源文件 | 低 | WPF 项目可以直接 `<ProjectReference>` Core,因为 namespace 冲突不存在了(WPF 不复用 `FluentCleaner.Services` 同名) |

---

## 3. 推荐策略:**就地替换**(策略 C)

理由:
- 用户原话"切换到WPF"暗示**目标单一 UI**,不再维护 WinUI 版本。
- Core 已经是独立库,UI 重写不影响业务。
- 分支隔离 + 单一入口,持续集成简单。

### 3.1 实施阶段(预计 6 ~ 10 个 PR)

#### Phase 0:分支与脚手架(本任务)
```
git checkout -b feature/wpf-ui
```
- 新建 `FluentCleaner.Wpf/` 项目,目标 `net10.0-windows`,`UseWPF=true`,`OutputType=WinExe`
- 更新 `.slnx`,**移除**原 `FluentCleaner/FluentCleaner.csproj`,加入 `FluentCleaner.Wpf/FluentCleaner.Wpf.csproj`
- 删除 `FluentCleaner.WinForms/` 孤儿目录
- 复制 `Assets/`、`Strings/`、`app.manifest` 到新项目
- 配置 `CommunityToolkit.Mvvm` 引用

#### Phase 1:Core 接入
- 将 `FluentCleaner.Core` 改为 `<ProjectReference>`(而非 `Compile Include` link)
- 删除重复 `Services/AppSettings.cs`、`Services/AiExplainer.cs`、`Services/CleaningService.cs`(让 Core 提供)
- *决策点*:Core 是否也需要改名为 `FCleaner.Core` 或加新 namespace 前缀?

#### Phase 2:本地化
- 选 A:**`.resx` 路线** — 标准 WPF,工具链成熟
- 选 B:**保留 `.resw`** — 自写 `IValueConverter` + `ResourceManager`,避免翻译者返工
- *建议*:先选 B(保留 .resw),后期可平滑迁移到 .resx

#### Phase 3:主窗口与导航
- 实现 `MainWindow.xaml`(WPF 版):`Grid` + `ListBox`(导航) + `ContentControl`(页面切换)
- 实现 `WindowChrome` 自定义标题栏(替代 ExtendsContentIntoTitleBar)
- 主题切换:Light/Dark 用 `ThemeDictionary`(`/Themes/Light.xaml`、`/Themes/Dark.xaml`)
- 背景降级:不实现 Mica,用 `Background="{DynamicResource WindowBackgroundBrush}"`

#### Phase 4:页面迁移
- `CleanerPage` — 双卡片布局,`Grid` + `DataGrid`/`ListView`(原用 `ItemsRepeater`)
- `SettingsPage` — 用 `Expander`/`TabControl` 替代 `NavigationView` 的二级菜单
- `CustomPage` — 列表 + 表单
- `TerminalPage` — `TextBox`(只读) + `ScrollViewer`
- `NewCleanerDialog` — `Window` 而非 `ContentDialog`
- `RuleLabWindow` — `Window`

#### Phase 5:ViewModel 适配
- `x:Bind` → `Binding`(XAML 端)
- `INotifyPropertyChanged` 已有(MVVM Toolkit)
- `RelayCommand` 不变

#### Phase 6:打包与发布
- 保留 `SelfContained=true`、`RuntimeIdentifiers=win-x64;win-arm64`
- `WindowsPackageType=None`(已经是 unpackaged)
- `app.manifest` 保留
- Winapp2.ini 仍随包发布

### 3.2 暂定目录结构

```
FluentCleaner/
├── FluentCleaner.slnx
├── FluentCleaner.Core/           (不变,业务库)
├── FluentCleaner.Wpf/            (新建,替换 FluentCleaner/)
│   ├── FluentCleaner.Wpf.csproj
│   ├── App.xaml + App.xaml.cs
│   ├── MainWindow.xaml + .cs
│   ├── Views/                    (原 Views/)
│   ├── ViewModels/               (原 ViewModels/)
│   ├── Services/
│   │   ├── ResourceService.cs    (重写为 .resw 兼容版本)
│   │   └── ... (AppSettings 等从 Core 引用)
│   ├── Converters/
│   ├── Themes/                   (Light.xaml / Dark.xaml)
│   ├── Assets/                   (图标)
│   ├── Strings/                  (原 14 种语言 .resw 全保留)
│   └── app.manifest
├── tests/                        (保留)
└── CLAUDE.md / README.md         (更新"如何构建"说明)
```

---

## 4. 用户决策(2026-08-10 已确认)

| 问题 | 决定 | 影响 |
|---|---|---|
| UI 控件策略 | **MahApps.Metro** | 引入 `MahApps.Metro` NuGet 包;`NavigationView`→`HamburgerMenu`,`InfoBar`→自定义或 `MaterialDesign` 提示 |
| 本地化方案 | **保留 .resw + 自写 ResourceManager** | 不破坏 14 种语言翻译;自写 `MarkupExtension` 把 `x:Uid` 转为 WPF `Binding` |
| Mica/Acrylic 背景 | **降级为纯色/主题色背景** | 不写 P/Invoke;`MainWindow.Background = DynamicResource WindowBackgroundBrush}` |
| 目标 .NET 版本 | **net10.0-windows**(沿用) | 与原项目保持一致 |
| Core 集成方式 | **`<ProjectReference>`** | 不再用 `<Compile Include>` link |
| 构建产物名 | **沿用 `FCleaner.exe`** | 用户已习惯 |
| 孤儿目录 | **一并删除 `FluentCleaner.WinForms/`** | 清理 |

---

## 5. 调整后的 NuGet 依赖(WPF 项目)

```xml
<PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
<PackageReference Include="MahApps.Metro" Version="2.4.10" />
<PackageReference Include="System.Text.Json" Version="8.0.5" />  <!-- Core 引用传递 -->
<PackageReference Include="Microsoft.Win32.Registry" Version="5.0.0" />  <!-- Core 引用传递 -->
```

`Microsoft.WindowsAppSDK` **删除**;`Microsoft.Windows.SDK.BuildTools` **删除**。
