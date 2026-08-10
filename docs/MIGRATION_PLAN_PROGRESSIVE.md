# 渐进式迁移路线图:Core 层从 feature/winforms-cleaner-scan-on-startup 分批引入

> **状态**: 草案 (2026-08-10)
> **分支**: `feature/wpf-ui`
> **目标**: 把 WinForms 分支已完成的 Core 重构按"叶子优先"分 6 轮引入,每轮独立 build + 验证
> **决策记录**: 见 `ADR-001-wpf-vs-winforms.md`(框架选择)、`ADR-002-mvvm-strictness.md`(分层)

---

## 为什么渐进

WinForms 分支的 Core 重构覆盖 70+ 文件,涉及:
- 4 个 Operations 子层(Analysis / Bootstrapping / FileSystem / Scanning)
- Configuration 层(内置条目 JSON 数据)
- Models/Abstractions 层(仓储模式)
- 60+ 测试

一次性 cherry-pick 会把整个 Core 替换掉 — 我们还没决定要不要所有这些设计(尤其 OperationsHost 的 DI 模型、BatchExecutor 的删除抽象、Robocopy 的执行策略)。渐进式让我们:
1. **每轮验证设计假设**:这一层在我们 WPF 分支里也站得住吗?
2. **失败回滚便宜**:只 pick 了 5 个文件时发现不合适,回滚 1 个 commit
3. **保留决策空间**:不强制接受 WinForms 分支的所有架构选择

---

## 总体路径(6 轮)

```
Round 1  ── FileSystem         (叶子)         24 文件 + 14 测试
Round 2  ── Data layer         (Models + Config)  ~10 文件 + 测试
Round 3  ── Analysis           (依赖 FileSystem)  ~15 文件 + 测试
Round 4  ── Scanning           (依赖 Analysis)   ~6 文件 + 测试
Round 5  ── Bootstrapping      (依赖所有下层)     ~3 文件 + 测试
Round 6  ── Tests for WPF      (VM + ViewModel)   新建
```

每一轮独立 commit、独立 build、独立跑测试套件。

---

## Round 1 — FileSystem 层

### 为什么先做这一层
- **零领域耦合**:不引用 `CleanerEntry` / `ScanResult`,只包 Win32 文件 API
- **建立接口+实现+测试的模式**:WinForms 分支每个工具都有 `IXxx` + `Xxx` + `Win32Xxx`,这正是 ADR-002 想要的 DIP 模式
- **后续层的基础**:Analysis / Scanning 都会用 IPathLister / IEmptyDirectoryPruner

### Cherry-pick 清单(Tier A: 必 pick)

**实现(24 个)** — `FluentCleaner.Core/Operations/FileSystem/`
```
DeleteFailure.cs                DeleteOptions.cs                DeleteProgress.cs
DeleteSummary.cs                 EmptyDirectoryPruner.cs          EntryInfo.cs
FileSystemEntryStatistics.cs    FileSystemPathLister.cs          FolderSizeFormatter.cs
FolderStats.cs                   IBatchRemover.cs                IEmptyDirectoryPruner.cs
IEntryStatistics.cs              IFolderWhitelist.cs             IPathLister.cs
KnownFolder.cs                   PathNormalizer.cs               RobocopyBatchRemover.cs
RobocopyResult.cs                WhitelistEntry.cs                Win32DeletePruner.cs
Win32Find.cs                     Win32Find.ZeroAlloc.cs          Win32FindEntryStatistics.cs
Win32FindFindPInvoke.cs          Win32FindPathLister.cs
```

**测试(14 个)** — `tests/FluentCleaner.WinForms.Tests/Core/Operations/FileSystem/`
```
DeleteSummaryTests.cs                    EmptyDirectoryPrunerParityTests.cs
EmptyDirectoryPrunerTests.cs              EnumerateEntriesZeroAllocParityTests.cs
FileSystemEntryStatisticsTests.cs         FileSystemPathListerTests.cs
FolderSizeFormatterTests.cs               PInvokeEndToEndPipelineTests.cs
PathListerParityTests.cs                  PathNormalizerTests.cs
RobocopyBatchRemoverTests.cs              RobocopyResultTests.cs
Win32DeletePrunerEdgeCaseTests.cs         Win32DeletePrunerTests.cs
Win32FindEntryStatisticsTests.cs          Win32FindGetFullPathTests.cs
Win32FindGetKnownFolderTests.cs           Win32FindPathListerTests.cs
Win32FindRecursiveTests.cs                Win32FindSumBytesAndCountTests.cs
Win32FindTests.cs                         Win32GetAttributesTests.cs
```

实际数 = 24 实现 + 28 测试 = 52 文件(超出预估)。

**Benchmarks** — `tests/FluentCleaner.Benchmarks/`
```
FluentCleaner.Benchmarks.csproj            Program.cs
```

### Cherry-pick 排除(Tier B/C)

**Tier B(暂不 pick)** — 留给后续轮次:
- `FluentCleaner.Core/Services/CleaningService.cs` — 等 Round 3 Analysis 一起合,避免重复合并冲突
- `FluentCleaner.Core/Services/PathExpander.cs` — 等 Round 4 Scanning 一起合
- `FluentCleaner.Core/Services/Winapp2Parser.cs` — 等 Round 4

**Tier C(永不 pick)**:
- `FluentCleaner.WinForms/*` — 整个 WinForms UI,我们不需要
- `tests/FluentCleaner.WinForms.Tests/Controls/*` — WinForms UI 测试
- `tests/FluentCleaner.WinForms.Tests/Operations/*` — WinForms 特定的 OperationsHost 测试
- `tests/FluentCleaner.WinForms.Tests/FluentCleaner.WinForms.Tests.csproj` — 引用 WinForms UI

### 我们这一轮的代码改动

**csproj 调整**:
- `FluentCleaner.Core/FluentCleaner.Core.csproj` — 加 24 个 `<Compile Include>`(如果 WinForms 分支已经 `<Compile>` 它们,我们 cherry-pick 后会冲突 — 需要手动检查)
- 新建 `tests/FluentCleaner.Core.Tests/FluentCleaner.Core.Tests.csproj` — xUnit + FluentAssertions,引用 Core
- 调整现有 `<Compile Include>` 顺序避免重复

**App.xaml.cs / Services**:不动。`FluentCleaner.Wpf/Services/CleaningService.cs` 维持现状,继续用 `Directory.EnumerateFiles`。FileSystem 接口作为"备选实现"存在,不强制接入。

### 验证清单

每步完成后跑:
```bash
dotnet build FluentCleaner.slnx -c Debug          # 0 错误
dotnet test tests/FluentCleaner.Core.Tests/        # Round 1 引入的测试全过
```

不跑:`dotnet test tests/FluentCleaner.WinForms.Tests/` — 引用了 WinForms UI,本地不会过。

### ADR

完成后写 `docs/ADR-003-filesystem-layer.md`:
- Context: 为什么先 pick FileSystem
- Decision: pick 全部 24 文件 + 14 测试,**不改 CleaningService**
- Consequences: 测试覆盖、接口模式验证、后续层基础

### 风险与回滚

| 风险 | 回滚 |
|---|---|
| 24 文件中某几个有隐藏依赖 | `git revert` 该 commit,记录冲突文件,Round 1.5 重试 |
| 测试编译失败(WinForms.Tests 的 csproj 被部分 pick) | 确保只 pick `Core/Operations/FileSystem/*.cs`,不 pick `FluentCleaner.WinForms.Tests.csproj` |
| CleaningService 与新接口命名冲突 | 不动 CleaningService,本轮不接入 |
| `Win32Find.cs` 的 P/Invoke 在 net9.0-windows 不兼容 | 用 `RuntimeInformation.IsOSPlatform` 守门;或者该类只 build 在 net8-windows |

---

## Round 2 — Data layer(Models/Abstractions + Configuration)

### Cherry-pick
- `FluentCleaner.Core/Models/Abstractions/*` — IRepository / InMemoryRepository / JsonRepository / JsonSettingsStore
- `FluentCleaner.Core/Configuration/*` — BuiltInCleanerEntries + BuiltInSystemWhitelist + JSON 数据
- `FluentCleaner.Core/Models/LastScanEntry.cs` + `ScanResultLine.cs`

### 我们这一轮的代码改动
- 评估 `JsonSettingsStore` 是否替代 `AppSettings` 的 JSON 序列化部分
- 如果是,**不强制替换**——只是把 `JsonSettingsStore` 作为可选项,后续 Round 再决定
- 评估 `BuiltInCleanerEntries.json` 数据格式是否与 `Winapp2.ini` 兼容

### ADR
`docs/ADR-004-data-layer.md`

---

## Round 3 — Analysis 层

### Cherry-pick
- `FluentCleaner.Core/Operations/Analysis/*` — BatchExecutor + PlanDeduplicator + IAnalysisStore + JsonAnalysisStore + 13 个文件

### 我们这一轮的代码改动 — **第一次重构**
- `CleaningService.Analyze` 改成组合 `IPathLister` + `IEntryStatistics` + `IEmptyDirectoryPruner`,不再直调 `Directory.EnumerateFiles`
- `CleaningService.Clean` 改成组合 `IBatchRemover`(robocopy)
- 保留 `CleaningService` 类本身,只换实现细节

### 风险
- Round 1 pick 的接口签名可能不完美,本轮才暴露
- CleaningService 大改 → 行为可能微变 → 测试覆盖是底线

### ADR
`docs/ADR-005-analysis-layer.md`

---

## Round 4 — Scanning 层

### Cherry-pick
- `FluentCleaner.Core/Operations/Scanning/*` — Winapp2Analyzer + DatabasePathResolver + EntryId + DatabaseConfig

### 我们这一轮的代码改动
- **关键决策**:WinForms 的 `Winapp2Analyzer` 与我们的 `Winapp2Parser` + `DetectionService` 职责重叠
- 选项 A:用 `Winapp2Analyzer` 替代 `Winapp2Parser`(WinForms 版本更新)
- 选项 B:`Winapp2Analyzer` 作为高层抽象,`Winapp2Parser` 作为底层
- 选项 C:并存,通过适配器

### ADR
`docs/ADR-006-scanning-layer.md`(需要包含上面的决策记录)

---

## Round 5 — Bootstrapping 层

### Cherry-pick
- `FluentCleaner.Core/Operations/Bootstrapping/*` — FluentCleanerBootstrapper + IAppSettingsProvider
- `FluentCleaner.Core/Operations/OperationsHost.cs`

### 我们这一轮的代码改动 — **第二次架构决策**
- `OperationsHost` 是 DI 容器等价物。引入 = 实质上引入 `Microsoft.Extensions.DependencyInjection`
- 这是 P1 服务化的"自然完成":从 Cherry-pick 进化到正式架构决策

### ADR
`docs/ADR-007-di-and-bootstrap.md`

---

## Round 6 — WPF 测试套件

### 我们的工作
- 新建 `tests/FluentCleaner.Wpf.Tests/`
- 测试 `ResourceService`(纯逻辑,易测)
- 测试 `CleanerPageViewModel`(stub Services 即可)
- 测试 `SettingsPageViewModel`(同上)

### 工具
- xUnit + FluentAssertions(从 WinForms.Tests 沿用)
- Moq 或 NSubstitute(可选,看 Round 5 是否引入)

---

## 跨轮注意事项

### Tier B 文件不要抢 cherry-pick
`CleaningService` / `PathExpander` / `Winapp2Parser` 在 WinForms 分支都有改进,但**我们自己已有**(从 Modern 复制)。在 Round 3 / 4 之前不要 pick,避免双份维护。届时手动合并:
1. 看 WinForms 版本与我们的差异
2. 决定哪些改进值得采用
3. pick WinForms 版本 + reapply 我们的本地 patch(如 sort-by-separator-count)

### 测试隔离
- `tests/FluentCleaner.Core.Tests/` 只引用 Core,不引用 WPF 项目
- 跨平台行为测试(Win32Find 在 net9.0-windows vs other TFM)用 `[Trait]` 标记

### ADR 编号继续
- ADR-001 = framework choice(已有)
- ADR-002 = MVVM strictness(已有)
- ADR-003 = filesystem layer(Round 1 后写)
- ADR-004 = data layer(Round 2)
- ADR-005 = analysis layer(Round 3)
- ADR-006 = scanning layer(Round 4)
- ADR-007 = DI and bootstrap(Round 5)
- ADR-008 = WPF tests(Round 6,可选)

---

## 完成标准

每轮完成的标志:
1. 所有 pick 的文件 cherry-pick 进 `feature/wpf-ui`
2. `dotnet build` 0 错误
3. 该轮 cherry-pick 的测试在新 `FluentCleaner.Core.Tests` 中全过
4. ADR 写好
5. 一个 commit,信息含"Round N: <layer>"

整条路径完成的标志:
1. 6 轮 commit 全部落地
2. Core 接口在 WPF 分支被实际使用(至少 CleaningService 部分接入)
3. `FluentCleaner.Wpf/Services/` 显著瘦身
4. 完整的测试套件跑过
5. CleanerPage 迁移可以基于新 Core 完成

---

## 进度追踪

| Round | 状态 | ADR | Commit |
|---|---|---|---|
| Round 1 - FileSystem | 待开始 | ADR-003 | — |
| Round 2 - Data layer | 待开始 | ADR-004 | — |
| Round 3 - Analysis | 待开始 | ADR-005 | — |
| Round 4 - Scanning | 待开始 | ADR-006 | — |
| Round 5 - Bootstrapping | 待开始 | ADR-007 | — |
| Round 6 - WPF tests | 待开始 | ADR-008 | — |
