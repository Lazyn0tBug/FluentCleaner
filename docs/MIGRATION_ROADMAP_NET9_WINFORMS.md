# 迁移路线图：FluentCleaner .NET 10 + WinUI 3 → .NET 9 + WinForms

> **约束**：用户开发机只有 .NET 9 SDK（无法构建 `net10.0-windows10.0.19041.0`）。
> **目标**：.NET 9 + WinForms，保持 `FluentCleaner.Core` 的可复用性，分阶段、可回滚。
> **范围**：UI 框架、运行时版本、本地化、CI/CD。

---

## 0. 决策背景（为什么是这个组合）

### 0.1 为什么必须先降到 .NET 9

- 当前 `FluentCleaner.csproj`：`net10.0-windows10.0.19041.0`（preview TFM）
- .NET 9 SDK 不能编译 net10.0 工程 → 当前仓库在你的机器上**根本无法 build**
- 任何"先迁移 UI 再改 TFM"的顺序都不可行——必须先解决编译前提

### 0.2 为什么选 WinForms 而不是其他

| 选项 | 取舍 |
|---|---|
| **WinForms** ✅ | GDI+ 渲染成熟、ARM64 原生支持、Designer 完整、自包含小、迁移现有 Classic 路径同源 |
| WPF | 比 WinForms 重，迁移成本更高，未必解决当前痛点 |
| MAUI | 不解决 Windows-only 桌面需求，反而引入新平台依赖 |
| Avalonia / Uno | 第三方、长期维护不确定、社区 < WinForms |

### 0.3 关键资产盘点（迁移前已就位）

- ✅ `FluentCleaner.Core` 是 `netstandard2.0` —— **业务逻辑层已与 UI 框架完全解耦**
- ✅ `CommunityToolkit.Mvvm 8.4.2` —— **`INotifyPropertyChanged` 抽象，WinForms 完全兼容**
- ✅ `FluentCleaner.Classic/` 存在（虽闭源）—— **证明 WinForms 版本在产品层面已被验证可行**
- ✅ 当前 csproj 用 `<Compile Include="..\Core\...">` 链接源码 —— Phase 2 会改成更干净的 ProjectReference

---

## 1. 迁移原则

1. **主分支永远可编译可运行** —— 任何阶段都不要长时间停留在 broken 状态
2. **一阶段 = 一个可验证的成果** —— 不是"做完一半"，而是"完成 Phase N + 通过验收清单"
3. **新工程并行** —— 不要原地改 WinUI，逐步建新的 WinForms 工程
4. **依赖保持双向兼容** —— `FluentCleaner.Core` 必须同时能服务 WinUI 3 旧工程和 WinForms 新工程，直到 Phase 12（退役 WinUI 3）
5. **每阶段都有 Go/No-Go 决策门** —— 验收不通过就停，不带病推进

---

## 2. 阶段路线图概览

```
Phase 0  环境准备                    [1 天]   ★ 阻塞前置
Phase 1  WinUI 3 留 net9 上运行       [2-3 天] ★ 当前默认工程仍可构建
Phase 2  WinForms 工程骨架            [2-3 天] ★ 新工程 hello world
Phase 3  TerminalPage POC            [1-2 天] ★ 首个页面 PoC
Phase 4  NewCleanerDialog 迁移        [1 天]  ★ 小对话框
Phase 5  RuleLabWindow 迁移           [1-2 天] ★ 独立窗口
Phase 6  CustomPage 迁移              [2-3 天] ★ 列表编辑
Phase 7  CleanerPage 迁移             [5-7 天] ★ 大页面（风险最高）
Phase 8  SettingsPage 迁移            [7-10 天] ★ 巨型页面（风险最高）
Phase 9  MainWindow 导航壳迁移         [3-5 天] ★ 应用骨架
Phase 10 本地化迁移                   [3-5 天] ★ 19 种 resw
Phase 11 默认项目切换                 [1 天]  ★ WinForms 成默认
Phase 12 退役 WinUI 3 工程             [1 天]  ★ 删旧工程
Phase 13 发布与分发                   [2-3 天] ★ CI/CD + release
                                  ─────────
                                  总计 ≈ 35-55 工作日
```

---

## 3. Phase 0：环境准备  `[1 天]`

### 目标
让当前 .NET 10 工程**能在你机器上编译运行**（即使接下来要换 UI 框架，编译前提必须先解决）。

### 任务
1. 确认 .NET 9 SDK 版本：
   ```powershell
   dotnet --list-sdks
   ```
   期望输出包含 `9.0.x`。如缺失：[.NET 9.0 SDK 下载](https://dotnet.microsoft.com/download/dotnet/9.0)
2. 安装 Visual Studio 2022 17.14.x（已发布）
   - 工作负载：**".NET 桌面开发"** （包含 WinForms Designer + .NET 9 SDK）
3. 检查 `WindowsAppSDK 2.0.1` 对 net9.0 的兼容性
   - 打开 [Microsoft.WindowsAppSDK NuGet](https://www.nuget.org/packages/Microsoft.WindowsAppSDK)
   - 确认 2.0.1 的 `TargetFrameworks` 包含 `net9.0-windows10.0.19041.0`
   - 如果不包含：升级到 2.3.1（最新 stable），评估 breaking changes
4. 备份当前 main 分支：`git checkout -b migration/net9-winforms-prep`

### 验收
- ✅ 当前 `FluentCleaner.sln` 能用 `dotnet build` 在你机器上成功 build
- ✅ WinUI 3 主窗口能在你机器上启动并显示

### 回滚
- 删除新分支，回到 main

---

## 4. Phase 1：WinUI 3 工程降到 net9  `[2-3 天]`

### 目标
**只改 TFM，不改 UI**。让 WinUI 3 工程编译到 net9.0-windows10.0.19041.0，验证 .NET 9 兼容。

### 任务

#### 1.1 改 `FluentCleaner.csproj`
```xml
<!-- 旧 -->
<TargetFramework>net10.0-windows10.0.19041.0</TargetFramework>

<!-- 新 -->
<TargetFramework>net9.0-windows10.0.19041.0</TargetFramework>
```

#### 1.2 改 `FluentCleaner.Core.csproj`
```xml
<!-- 旧 -->
<TargetFramework>netstandard2.0</TargetFramework>
<!-- 旧 NuGet：System.Text.Json 8.0.5、IndexRange 1.0.3、Microsoft.Win32.Registry 5.0.0 -->

<!-- 新 -->
<TargetFramework>net9.0</TargetFramework>
<!-- net9 内置 System.Text.Json、Microsoft.Win32.Registry，删除对应 NuGet -->
<!-- IndexRange 仍需要吗？检查 Core 代码有没有 a[..^1] 语法 -->
```

#### 1.3 升级 `CommunityToolkit.Mvvm`
- 8.4.2 已兼容 net9.0-windows，**保留**
- 如果升级到 8.5+：先看 [CHANGELOG](https://github.com/CommunityToolkit/dotnet/blob/main/CHANGELOG.md) 的 breaking changes

#### 1.4 升级 `Microsoft.WindowsAppSDK`
- 2.0.1 → 2.3.1（latest stable，2026-07-16）
- 同时升级 `Microsoft.Windows.SDK.BuildTools` 到配套版本

#### 1.5 验证
```powershell
dotnet restore
dotnet build -c Release
dotnet run --project FluentCleaner
```

### 验收
- ✅ WinUI 3 工程在 net9.0 上**完整功能**运行（所有 7 个页面、所有 ViewModel）
- ✅ 19 种语言本地化仍正常显示
- ✅ Self-contained 仍可发布

### 风险
- WindowsAppSDK 2.3.1 vs 2.0.1 的 XAML breaking changes（低概率）
- net10 → net9 失去了 .NET 10 runtime perf 改进（但 FluentCleaner 不是 perf-critical）

### 回滚
- `git revert` 整个 Phase 1 commit

---

## 5. Phase 2：WinForms 工程骨架  `[2-3 天]`

### 目标
**新工程 `FluentCleaner.WinForms` 与 WinUI 3 并存**，能 build，能启动空窗口。

### 任务

#### 2.1 新建工程文件 `FluentCleaner.WinForms/FluentCleaner.WinForms.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net9.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <RootNamespace>FluentCleaner.WinForms</RootNamespace>
    <AssemblyName>FCleaner.WinForms</AssemblyName>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.4.2" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="..\FluentCleaner.Core\FluentCleaner.Core.csproj" />
  </ItemGroup>
</Project>
```

#### 2.2 把 FluentCleaner.csproj 里的 `<Compile Include="..\Core\...">` 改成 ProjectReference
- ⚠️ **必须 Phase 1 之后做**：Core 升到 net9.0 才能被 WinForms 引用
- 这步是**清理性重构**，独立于 UI 迁移，可选放在 Phase 1 或 Phase 2

#### 2.3 写一个最小 `Program.cs`
```csharp
namespace FluentCleaner.WinForms;
internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
```

#### 2.4 写一个空 `MainForm.cs`
```csharp
namespace FluentCleaner.WinForms;
public partial class MainForm : Form
{
    public MainForm()
    {
        Text = "FluentCleaner (WinForms POC)";
        Width = 800; Height = 600;
    }
}
```

#### 2.5 接入 `FluentCleaner.slnx`
```xml
<Project Path="FluentCleaner.WinForms/FluentCleaner.WinForms.csproj" />
```

### 验收
- ✅ WinForms 工程独立 build 成功
- ✅ 启动后看到空窗口
- ✅ WinUI 3 工程仍能正常 build 运行（并存）

### 风险
- Core 升 net9 后某个 netstandard2.0 API 不可用 —— **Phase 1 已验证**
- WinForms Designer 报 IDE 错误 —— 重启 VS

### 回滚
- 删除 `FluentCleaner.WinForms/` 目录，从 slnx 移除引用

---

## 6. Phase 3：TerminalPage POC  `[1-2 天]`

### 目标
**最小化验证"WinForms 能复刻 WinUI 页面"**。挑最小的页面（56 行 XAML）。

### 任务
1. 在 WinForms 工程里建 `Forms/TerminalForm.cs`（partial class，含 `InitializeComponent`）
2. 用 Designer 摆控件或手写 `Controls.Add()` 还原 XAML 结构
3. 写代码后置：复刻 `TerminalPage.xaml.cs` 的行为
4. 不接 ViewModel，先用 mock 数据
5. 编译、运行、手动验证

### 验收
- ✅ TerminalForm 显示与 WinUI TerminalPage 视觉等价（允许合理降级）
- ✅ 交互行为（按钮、日志输出）一致

### 决策门
> **如果 Phase 3 通过**：迁移路径完全成立，进入 Phase 4-9
> **如果 Phase 3 卡住超过 2 天**：停下来重新评估，可能要为某些 WinUI 控件写自定义 WinForms 控件

### 回滚
- 删除 TerminalForm，WinForms 工程回到空 MainForm 状态

---

## 7. Phase 4-9：按页面迁移  `[累计 20-30 天]`

### 顺序（按风险/价值排序）

| Phase | 页面 | XAML 行数 | 关键 WinUI 控件 | 预估 |
|---|---|---|---|---|
| 4 | NewCleanerDialog | 57 | ContentDialog | 1 天 |
| 5 | RuleLabWindow | 67 | 独立 Window | 1-2 天 |
| 6 | CustomPage | 143 | ListView 编辑 | 2-3 天 |
| 7 | CleanerPage | 462 | ItemsRepeater/ListView + 详情面板 | 5-7 天 |
| 8 | SettingsPage | 791 | 多 TabControl + ComboBox 双向绑定 | 7-10 天 |
| 9 | MainWindow 导航壳 | 137 | NavigationView + Frame | 3-5 天 |

### 每个 Phase 的统一模板

#### 任务（每页）
1. **复制 ViewModel**（如有）—— 大多数可直接复用，少数需要去掉 `DispatcherQueue` 调用
2. **Designer 或手写 Form**
   - 等价控件映射表见 `docs/EVAL_WINUI_VS_WINFORMS.md` 第 4 节
3. **代码后置绑定**
   - `BindingSource` 替代 `x:Bind`
   - `DataGridView` + `VirtualMode` 替代大列表
4. **本地化字符串**
   - 暂时用本地 C# 字符串常量（Phase 10 统一处理）
5. **手动测试清单**：列场景，逐个验证

#### 每页的验收
- ✅ WinForms 版与 WinUI 版视觉/行为一致
- ✅ ViewModel 数据双向绑定正确
- ✅ 异常路径与 WinUI 版一致

#### 每页的回滚
- `git revert` 该 Phase 的 commit
- WinForms 工程保留但不含该 Form

### 关键控件映射（再次提醒）

| WinUI | WinForms |
|---|---|
| NavigationView | SplitContainer + ListView |
| Frame.Navigate | TabControl / 自定义切换 |
| ItemsRepeater / ListView | DataGridView + VirtualMode |
| ContentDialog | Form.ShowDialog() |
| Expander | 自绘 / 第三方 |
| InfoBar | Panel + Label |
| TeachingTip | ToolTip |
| ProgressRing | ProgressBar (Style = Marquee) |
| Mica/Acrylic backdrop | BackColor + 自定义绘制 |

---

## 8. Phase 10：本地化迁移  `[3-5 天]`

### 目标
把 19 种语言 × 7 文件的 `.resw` 资源转换为 WinForms 可消费的格式。

### 决策：两种实现路径

| 方案 | 描述 | 工作量 | 后续成本 |
|---|---|---|---|
| **A: resw → resx** | XML 到 XML 转换，写一次脚本 | 1-2 天脚本 + 1 天测试 | 与 WinForms 生态原生契合 |
| **B: resw → JSON（仿 Classic）** | 运行时 ResourceManager 读 JSON | 2-3 天实现 + 1 天测试 | 加新语言零编译 |

**推荐方案 B**（仿 Classic 的 JSON 方案），因为：
- 与现有 FluentCleaner.Classic 路径一致
- 加新语言只需拖一个 JSON 文件进 `Localization/`
- 19 种语言 × 7 文件 = 133 个 resw 全部解放出来变成 19 个 JSON

### 任务（方案 B）
1. 在 WinForms 工程建 `Localization/en.json`、`Localization/de.json` ... 共 19 个
2. 写 `Services/JsonResourceService.cs`：启动时读 `Localization/{lang}.json`，提供 `GetString(key)` API
3. 把 WinForms 各 Form 中的所有 `Text = "..."` 改成 `Text = JsonResourceService.GetString("CleanerPage.Title")`
4. 添加"语言切换"菜单项 + 运行时 reload
5. 写 `scripts/resw-to-json.py`（一次性，把现有 resw 转 JSON）

### 验收
- ✅ 切到任意语言，UI 文本完整切换
- ✅ 缺失 key 自动 fallback 到 en
- ✅ 加新语言只需拖 JSON

---

## 9. Phase 11：默认项目切换  `[1 天]`

### 目标
WinForms 成为用户开箱即用的版本。

### 任务
1. `FluentCleaner.slnx` 调整启动项目为 `FluentCleaner.WinForms`
2. CI/CD pipeline 的 build job 改为默认 build WinForms 工程
3. README.md 更新徽章、截图、命令
4. release 工作流产出 WinForms 版本的 zip
5. WinUI 3 工程标记为 `[Legacy]` 或类似，但**暂不删除**（保留 Phase 12 决策门）

### 验收
- ✅ 全新 checkout + `dotnet run` 启动的是 WinForms 版
- ✅ GitHub release 下载的是 WinForms artifact
- ✅ WinUI 3 工程仍可手动 build（标注为遗留）

---

## 10. Phase 12：退役 WinUI 3 工程  `[1 天]` —— **决策门**

> **这一阶段必须确认后再执行**。WinUI 3 工程是 FluentCleaner 在公开仓库的"原版"，删除是不可逆操作。

### 进入条件（必须全部满足）
- [ ] Phase 11 已发布至少 1 个 WinForms-only release
- [ ] 至少 30 天内未收到用户要求 WinUI 版的 issue
- [ ] 所有 issue 模板、文档已移除对 WinUI 3 的引用
- [ ] WinForms 版所有 Phase 4-9 页面无 critical bug

### 任务
1. 删除 `FluentCleaner/` 目录
2. `FluentCleaner.slnx` 移除 WinUI 项目
3. `Microsoft.WindowsAppSDK`、`Microsoft.Windows.SDK.BuildTools` NuGet 引用全部清理
4. 移除 GitHub Actions 中 WindowsAppSDK workload 安装步骤
5. 更新 CLAUDE.md / README.md / docs/ 索引

### 验收
- ✅ `dotnet build FluentCleaner.slnx` 仅 build 一个 UI 工程（WinForms）
- ✅ 没有遗留的 WinUI 引用

---

## 11. Phase 13：发布与分发  `[2-3 天]`

### 任务
1. 配置三种发布产物：
   - **Framework-dependent portable** (~5 MB) — 默认
   - **Self-contained x64** (~30 MB) — 给不便装运行时的用户
   - **Self-contained ARM64** (~30 MB) — 给 Surface Pro X / Snapdragon 用户
2. GitHub Actions：
   - `windows-2022` runner（已预装 VS 2022 + .NET 9 SDK）
   - **不需要** WindowsAppSDK workload（已退役）
   - 三平台并行 build
3. release 工作流自动产出三个 zip 上传
4. 写 `docs/RELEASE.md` 描述版本号规则

### 验收
- ✅ 三种产物都能在干净 Windows 11 上启动
- ✅ ARM64 版在 Surface Pro X 上原生运行（无 x64 模拟）

---

## 12. 跨阶段关注（贯穿全程）

### 12.1 持续做的事
- **每个 Phase 完成后写一份 `docs/phases/PHASE-N.md` 简报**：做了什么、遇到了什么、决策记录
- **保持 main 分支每个 commit 都可 build**：用 CI 强制
- **每周回顾 Go/No-Go 决策门**：本路线图不是死线，是参考

### 12.2 不要做的事
- ❌ 不要在迁移期间加新功能（除非是该 Phase 必须的）
- ❌ 不要原地改 WinUI 3 工程（除非是 Phase 1 的 TFM 降级）
- ❌ 不要在 Phase 7/8 高风险页面前跳到 Phase 11（必须先把所有页面跑通）

### 12.3 沟通
- 在 README 加一个 "Migration Status" 徽章
- 在每次 release notes 里标注当前 Phase
- Issue 模板增加 `affected-edition: winui / winforms / both`

---

## 13. 风险登记表

| 风险 | 概率 | 影响 | 缓解 |
|---|---|---|---|
| WindowsAppSDK 2.0.1 不支持 net9 | 低 | 高 | Phase 0 验证；不行就升 2.3.1 |
| CleanerPage 462 行迁移中发现不可逆设计冲突 | 中 | 高 | Phase 3 POC 提前暴露；如果冲突回退到 Phase 2 |
| SettingsPage 791 行复杂度超预期 | 高 | 高 | 拆分多个 TabControl 子 UserControl；按功能切片迁移 |
| 19 种语言 resw 转 JSON 丢失部分资源 | 中 | 中 | 写转换脚本时打印 key 数对比；CI 跑 key 一致性测试 |
| 用户群强烈偏好 WinUI 3 | 低 | 高 | Phase 12 是决策门，不要过早删 |
| ARM64 开发者机器上 WinForms Designer 出问题 | 极低 | 低 | VS 2022 17.14 已原生支持 |

---

## 14. 验收清单（每个 Phase 通用）

- [ ] `dotnet build -c Release` 通过，零 warning
- [ ] 所有单元测试通过（如有）
- [ ] WinForms 工程独立可运行
- [ ] WinUI 3 工程（Phase 12 前）仍可运行
- [ ] 现有用户数据（设置、扫描结果）向后兼容
- [ ] 至少一次手动 smoke test 走完所有页面
- [ ] Phase 文档写完
- [ ] Commit message 引用本路线图 Phase 编号

---

## 15. 时间表与里程碑

```
Week 1   │ Phase 0, 1        → 里程碑 M1: net9 上 WinUI 3 可运行
Week 2   │ Phase 2           → 里程碑 M2: WinForms 骨架可启动
Week 3   │ Phase 3, 4        → 里程碑 M3: TerminalPage + NewCleanerDialog 跑通
Week 4-5 │ Phase 5, 6        → 里程碑 M4: 独立窗口 + 自定义页面迁移
Week 6-8 │ Phase 7           → 里程碑 M5: CleanerPage 迁移完成（最大风险）
Week 9-11│ Phase 8           → 里程碑 M6: SettingsPage 迁移完成
Week 12  │ Phase 9           → 里程碑 M7: MainWindow 导航壳完成
Week 13  │ Phase 10          → 里程碑 M8: 本地化迁移完成
Week 14  │ Phase 11, 13      → 里程碑 M9: 默认 WinForms + 发布
Week 15+ │ Phase 12 决策门   → 里程碑 M10: 退役 WinUI 3（条件满足时）
```

---

## 16. 相关文档

- [`EVAL_WINUI_VS_WINFORMS.md`](./EVAL_WINUI_VS_WINFORMS.md) —— 三轴对比评估
- 本文档配套：每完成一个 Phase 创建 `docs/phases/PHASE-N.md` 简报

---

## 附录 A：待团队输入（影响估算）

> 以下数据直接影响 Phase 估算，填完后再校准时间表。

<!-- TODO: 团队填写 -->

- **团队规模**：______ 人
- **每人每周可用于迁移的时间**：______ 小时
- **当前 main 分支是否在持续加新功能**：
- **是否有用户已对当前 WinUI 3 提过 issue**：
- **Visual Studio 版本**：______（必须 ≥ 17.14）
- **.NET 9 SDK 是否已安装**：

---

## 附录 B：环境验证脚本（Phase 0 跑一次）

```powershell
# 验证 .NET 9 SDK
dotnet --list-sdks | Select-String "9\."

# 验证 Visual Studio（含 WinForms 工作负载）
# 在 VS Installer 中确认 ".NET 桌面开发" 已勾选

# 验证 WindowsAppSDK 2.0.1 的 TFM 支持
# 打开 https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.0.1
# 检查 "Dependencies" → 确认 net9.0-windows10.0.19041.0 在列表
```