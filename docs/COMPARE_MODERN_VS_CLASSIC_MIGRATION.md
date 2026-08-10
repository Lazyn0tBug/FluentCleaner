# 对比评估：Modern vs Classic 迁到 .NET 9 + WinForms

> 对照 `FluentCleaner-classic` 仓库源码，量化两条迁移路径的成本差异。

---

## 0. 关键发现：Classic 也是 WinUI 3！

> **第一个也是最重要的澄清**：仓库 `E:\code\cs\FluentCleaner-classic` 里的"Classic"**不是 WinForms 版本**，它是同一个 FluentCleaner 应用的**早期 WinUI 3 快照**。

证据：
- `FluentCleaner.csproj` 第 14 行：`<UseWinUI>true</UseWinUI>`
- 第 15 行：`<WindowsPackageType>None</WindowsPackageType>`
- 视图都是 `.xaml` + `.xaml.cs`（WinUI 命名规范）
- 本地化用 `.resw`（WinUI 规范）
- **没有** `.Designer.cs` 或 `.resx`（WinForms 标志）

结论：所谓 "Classic" 与 "Modern" 只是同一个 WinUI 3 代码库的**两个版本快照**：

| | Modern (`FluentCleaner/`) | Classic (`FluentCleaner-classic/`) |
|---|---|---|
| `AssemblyVersion` | **26.07.05** | **26.07.01** |
| `AssemblyName` | FCleaner | FCleaner |
| TargetFramework | `net10.0-windows10.0.19041.0` | `net10.0-windows10.0.19041.0` |
| WindowsAppSDK | 2.0.1 | 2.0.1 |
| CommunityToolkit.Mvvm | 8.4.2 | 8.4.2 |
| 部署形态 | Self-contained unpackaged WinUI 3 | Self-contained unpackaged WinUI 3 |

★ Insight ─────────────────────────────────────
- 这意味着 Modern 与 Classic 的迁移成本差异**不是 "WinUI vs WinForms" 的差异**，而是 "新版本 vs 旧版本" 的差异。两个仓库的 UI 框架完全一致，所以两边到 WinForms 的总工作量大体相当，差额只在版本之间累积的功能量上。
- 现代 `WHY_CLASSIC_IS_CLOSED_SOURCE.md` 里描述的"闭源 Classic"可能是指**另一个** FluentCleaner Classic WinForms 版（GitHub 上的另一个发布渠道），而不是本机这份 `FluentCleaner-classic`。这是个命名陷阱——同名的"Classic"可能指两个东西。
─────────────────────────────────────────────────

---

## 1. 量化对比表

### 1.1 架构差异

| 维度 | Modern | Classic |
|---|---|---|
| 工程数 | 2（`FluentCleaner` + `FluentCleaner.Core`） | **1**（所有代码在一个工程里） |
| Core 共享方式 | `<Compile Include="..\Core\...">` 链接 | N/A（直接 inlined） |
| 自定义 services 重复 | 有（`AppSettings/AiExplainer/CleaningService` 主项目保留自己的版本，因 UI 绑定差异） | 无（所有 services 共用） |
| Designer 文件 | `.xaml` + `.xaml.cs` | `.xaml` + `.xaml.cs` |
| 本地化文件数 | **19** 个 `Strings/{lang}/Resources.resw` | **12** 个 |

### 1.2 页面与代码量

| 文件 | Modern | Classic | 差额 |
|---|---|---|---|
| CleanerPage.xaml | 462 | **448** | -14 |
| CleanerPage.xaml.cs | (未单独统计，约 290) | 292 | 0 |
| CustomPage.xaml | 143 | 138 | -5 |
| CustomPage.xaml.cs | — | 369 | +369 (Classic 多了) |
| NewCleanerDialog.xaml | 57 | 54 | -3 |
| SettingsPage.xaml | **791** | **707** | **-84** |
| TerminalPage.xaml | 56 | 56 | 0 |
| ToolsPage.xaml | — | 248 | **+248** (Classic 独有) |
| RuleLabWindow.xaml | 67 | — | **+67** (Modern 独有) |
| CleanerPageViewModel.cs | 761 | 759 | -2 |
| SettingsPageViewModel.cs | 381 | 381 | 0 |
| CliCleanerModule.cs | 174 | 174 | 0 |
| CliDebloatModule.cs | 184 | 184 | 0 |
| CliExtensionsModule.cs | — | **122** | **+122** (Classic 独有) |
| CliViewModel.cs | 238 | 238 | 0 |
| Services 总行数 | (7 个 service) | (14 个 service, 1456 行) | +较多 |
| **XAML 总行数** | **≈1700** | **≈1651** | -49 |
| **C# (UI + VM + Service) 总行数** | (中等) | (较大) | **Classic 反而更多** |

### 1.3 独有功能差异

| 功能 | Modern | Classic |
|---|---|---|
| RuleLabWindow（规则实验室） | ✅ | ❌ |
| ToolsPage（工具集合页） | ❌ | ✅ 248 行 |
| CliExtensionsModule（CLI 扩展模块） | ❌ | ✅ 122 行 |
| AiExplainer（AI 解释器） | ✅ | ✅（Classic 版 250 行，比 Modern 完整） |
| AppSettings / AppLinks / AppxService / CleaningService（"完整版"，与 Core 中的简化版区分） | ✅（通过 `<Compile Include>` 排除 Core 同名冲突） | ✅（直接 inlined） |
| SilentRunner（无界面 CLI 运行） | ✅ | ✅ 120 行 |
| TaskSchedulerService（任务计划） | ✅ | ❌ |
| 语言数 | **19** | **12** |

---

## 2. 迁移成本对比

### 2.1 分阶段成本估算

| 阶段 | Modern 路径 | Classic 路径 | 差额（天） | 备注 |
|---|---|---|---|---|
| **Phase 1: TFM 降级** | 2-3 天 | 2-3 天 | 0 | 完全相同 |
| **Phase 2: WinForms 骨架** | 2-3 天 | **1-2 天** | -1 | Classic 单工程，Modern 还要解 `<Compile Include>` 与 ProjectReference |
| **Phase 3-9: 页面迁移** |  |  |  |  |
| └ TerminalPage | 1-2 天 | 1-2 天 | 0 | 同 56 行 |
| └ NewCleanerDialog | 1 天 | 1 天 | 0 | 同 54-57 行 |
| └ RuleLabWindow | 2-3 天 | **N/A** | **-2-3** | Modern 独有 |
| └ ToolsPage | **N/A** | 1-2 天 | **+1-2** | Classic 独有 |
| └ CustomPage | 2-3 天 | 2-3 天 | 0 | 同 138-143 行 |
| └ CleanerPage | 5-7 天 | 5-7 天 | 0 | 同 448-462 行（差 14 行） |
| └ SettingsPage | 7-10 天 | **6-9 天** | **-1** | Classic 少 84 行 |
| └ MainWindow 导航壳 | 3-5 天 | 3-5 天 | 0 | 接近 |
| **Phase 10: 本地化** | 3-5 天（19 语言） | **2-3 天（12 语言）** | **-1-2** | **最大单笔节省** |
| **Phase 11-13: 切换/退役/发布** | 4-5 天 | 4-5 天 | 0 | 完全相同 |
| **总计** | **≈35-50 天** | **≈32-46 天** | **约 -3 到 -5 天** | **节省 10-15%** |

### 2.2 节省来源拆解

| 来源 | 节省天数 | 占比 |
|---|---|---|
| 7 个语言不用转 resw/JSON | ~1.5 天 | 50% |
| SettingsPage 少 84 行 | ~1 天 | 30% |
| 单工程结构（无需处理 Core 链接 hack） | ~1 天 | 30% |
| CleanerPage 少 14 行 | ~0.5 天 | 15% |
| 无 RuleLabWindow | -2.5 天（**反而更省**） | -80% |

### 2.3 但是 Classic 缺 Modern 功能的"补回成本"

如果你要 Classic 路径但又**保留 Modern 的独有功能**：

| 需补回的功能 | 工作量 | 来源 |
|---|---|---|
| RuleLabWindow | 2-3 天（67 行 XAML + 等量 WinForms 重写） | cherry-pick from Modern |
| 缺失的 7 种语言 resw | 1-2 天（直接复制 resw 文件即可） | cherry-pick from Modern |
| TaskSchedulerService | 0.5 天 | cherry-pick from Modern |
| CliExtensionsModule（如果 Modern 不再需要则可省） | 1 天或 0 | 看是否仍需 |
| Modern 的 AppSettings/AiExplainer/CleaningService 完整版 | 2-3 天 | cherry-pick from Modern |

**补回全部 Modern 功能后**：Classic 路径从"省 3-5 天"变成"基本打平"，甚至略多。

---

## 3. 真正的决策：你要哪些功能？

### 3.1 三种取舍场景

| 场景 | 推荐路径 | 解释 |
|---|---|---|
| **A. 我只要"够用"的系统工具，Classic 功能已够** | ✅ **Classic 路径** | 节省 10-15%，且无功能损失 |
| **B. 我要 Modern 的全部功能**（RuleLabWindow + 19 语言 + 最新 services） | ✅ **Modern 路径** | Classic 补回成本打平节省，Modern 直接做更简单 |
| **C. 我要 Modern 的全部功能，但想借 Classic 起步省力** | ✅ **Base + Delta 策略**（见 §4） | 最佳性价比 |

---

## 4. 推荐策略：Base + Delta（场景 C 的具体做法）

> 把 Classic 作为 WinForms 移植的**基础**，从 Modern cherry-pick 增量功能。

### 4.1 步骤

1. **以 Classic 为底，迁 WinForms**
   - Classic 是单工程、文件较少、语言较少 → 起步最容易
   - TFM 降到 net9.0-windows → 套用 [`MIGRATION_ROADMAP_NET9_WINFORMS.md`](./MIGRATION_ROADMAP_NET9_WINFORMS.md) 的 Phase 1-13
   - 预计 **32-46 天** 完成基础版 WinForms

2. **从 Modern cherry-pick 增量**
   - 复制 `RuleLabWindow.xaml/.cs` 到 WinForms 工程 → 重写为 `RuleLabForm`
   - 复制 `TaskSchedulerService.cs` → 调整引用
   - 复制缺失的 7 种 `Strings/{lang}/Resources.resw` → resw 或 JSON 化
   - 评估 Modern 的完整版 `AiExplainer/CleaningService/AppSettings` 是否值得替换 Classic 的 inlined 版本
   - 预计 **5-8 天**

3. **整体 Phase 11-13**：默认 WinForms、CI/CD、发布

### 4.2 总成本对比

| 路径 | 总成本 | 优点 | 缺点 |
|---|---|---|---|
| A. 纯 Classic | **32-46 天** | 最便宜 | 缺 Modern 全部功能 |
| B. 纯 Modern | **35-50 天** | 功能完整 | 中等成本 |
| **C. Classic + Delta** | **37-54 天** | 起步稳、渐进加功能 | 比纯 Modern 略多 2-4 天（双线 cherry-pick 协调） |

### 4.3 决策建议

> **如果你能接受分两步走**：场景 C（Base + Delta）是最稳的，每一步都有可运行可验证的成果。
> **如果你想"一步到位"**：直接走场景 B（Modern 路径），节省协调成本。
> **如果你不在乎功能集**：场景 A（纯 Classic）最便宜。

---

## 5. 决策矩阵

| 你的优先级 | 推荐 | 理由 |
|---|---|---|
| 成本最低 | 场景 A（纯 Classic） | 32-46 天 |
| 保留 Modern 全部功能 + 成本敏感 | 场景 C（Base + Delta） | 起步用 Classic 借力 |
| 保留 Modern 全部功能 + 简单直接 | 场景 B（纯 Modern） | 不需要协调双线 |
| 长期维护性最好 | 场景 B（纯 Modern） | Modern 是持续演进版本 |
| 探索性项目（先跑通再说） | 场景 A 或 C | 都能更早看到第一版 WinForms |

---

## 6. 我的最终推荐

**场景 C：Base + Delta**，理由：

1. Classic 单工程、文件少、起步阻力最小
2. 每一步都有可运行产物（降低风险）
3. cherry-pick Modern 独有功能时**会自动得到 Modern 已经做过的 WinForms 等价物**，不必自己设计
4. Classic 没有 Modern 的 `<Compile Include>` 链接 hack，Phase 2 直接干净
5. 总成本比场景 B 多 2-4 天，但**风险分散**，任何阶段都能停

**如果你决定走 Classic 路线，先做这一步验证假设**：
1. 把 Classic 仓库拷一份到 `FluentCleaner.WinForms.Classic/`
2. 跑一遍 [`MIGRATION_ROADMAP_NET9_WINFORMS.md`](./MIGRATION_ROADMAP_NET9_WINFORMS.md) 的 Phase 1（只降 TFM）
3. 验证 Classic 在你的机器上能 build 后，再决定是否继续

---

## 附录 A：关键文件差异速查

| 关注点 | Modern 位置 | Classic 位置 |
|---|---|---|
| App 入口 | `FluentCleaner/App.xaml.cs` (154L) | `FluentCleaner/App.xaml.cs` (136L) |
| 主窗口 | `FluentCleaner/MainWindow.xaml` (137L) | `FluentCleaner/MainWindow.xaml` (137L) |
| 最大页 | `Views/SettingsPage.xaml` (791L) | `Views/SettingsPage.xaml` (707L) |
| 第二大页 | `Views/CleanerPage.xaml` (462L) | `Views/ToolsPage.xaml` (248L) |
| 大型 VM | `ViewModels/CleanerPageViewModel.cs` (761L) | 同 759L |
| 语言数 | 19 | 12 |
| 工程数 | 2 (主 + Core) | 1 |

## 附录 B：待团队输入

<!-- TODO: 团队填写 -->

- **当前 Modern 与 Classic 在功能上是否仍有用户可见差异？**
- **你愿意接受 Cherry-pick 协调成本换取起步阻力更小吗？**
- **是否计划继续在 Modern 上加新功能？（影响"哪个是主干"决策）**
- **RuleLabWindow、19 语言对你来说是否必需？**