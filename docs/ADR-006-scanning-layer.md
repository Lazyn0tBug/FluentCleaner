# ADR-006: Scanning layer (Round 4) — selective cherry-pick + 真缺口修补

> **Status**: Accepted (2026-08-11)
> **Deciders**: Project author
> **Branch**: `feature/wpf-ui`
> **Depends on**: Round 1 (FileSystem abstractions), Round 2 (data files)
> **Companion**: [`MIGRATION_PLAN_PROGRESSIVE.md`](MIGRATION_PLAN_PROGRESSIVE.md) — Round 4

---

## Context

WinForms 分支的 Operations Layer 在 [`ADR-003-operations-layer.md`](ADR-003-operations-layer.md) 中定义了一整套"功能与 IO 分离"的抽象:
- `IPathLister` / `IBatchRemover` / `IEmptyDirectoryPruner` / `IEntryStatistics` (FileSystem)
- `IAnalysisStore` / `IDeleteJournal` / `IInstructionPlanner` / `IBatchExecutor` (Analysis / orchestration)
- `IFolderWhitelist` + `BuiltInSystemWhitelist` (data-driven whitelist)

WPF 分支已完成:
- Round 1 cherry-pick → 4 个 FileSystem 接口已在生产用(CleaningService 完全组合化)
- Round 2 cherry-pick → `BuiltInCleanerEntries` + `JsonSettingsStore`
- Round 3 → CleaningService 真正消费 `IBatchRemover` / `IEmptyDirectoryPruner` / `IEntryStatistics` / `IPathLister`

**审计当前实现 vs WinForms 设计哲学**(ADR-003 + V5 Review):

### 已满足设计哲学 ✅
- CleaningService 完全 DI(4 个 FileSystem 接口)
- 失败隔离(per-FileKey try/catch + per-path IBatchRemover)
- 数据驱动(`BuiltInCleanerEntries.json` + `systemWhitelist.json` 已部署)
- 进度转发(Round 3.2 修复: `DeleteProgress` → `IProgress<string>`)
- UI/功能分离(ADR-002)

### 真缺口(必须补)— 当前实现**没有的功能**

| 缺口 | 当前实现 | 影响 |
|---|---|---|
| **数据驱动的文件夹白名单** | `CleaningService.ProtectedSegments` 硬编码 1 项 | 添加新保护规则需改代码+重新编译 |
| **目录-优先删除顺序**(ADR-003 §7,2x 用户反馈) | `CleaningService.Clean` 按 FilesToDelete 列表顺序删除 | 大 folder 先删所有子文件再删目录,慢 + 易锁失败 footgun |
| **`Analyze` 真异步化**(ADR-003 §c) | `Task.Run(() => Analyze(...), token)` 仍占 UI 线程时间 | 大 entry(Firefox Caches ~8600 文件)冻结 UI |

### 假缺口(WinForms 有但当前没需求)— **不该补**

| 缺口 | 不补的理由 |
|---|---|
| `IAnalysisStore`(JSON 快照) | CleanerPageViewModel 直接构 VM 对象在内存,没"上次扫描"持久化需求 |
| `IDeleteJournal`(append-only 日志) | 当前 UI 没显示"删了哪些",无 journal feature |
| `IInstructionPlanner` + `IBatchExecutor` | 当前 CleaningService 直接编排,无"Subcategory 分组/folder-first" 编排需求 |
| `EntryId` 复合 ID(`<StableKey>.<Ordinal>.<NNN>`) | CleanerEntry 已有 Section/Name 作 ID,无需换格式 |
| SQLite 迁移(Phase 12) | scan history 还小,JSON 够用 |
| 跨进程 journal 安全 | 单 writer 假设,文档化即可 |
| `Winapp2Analyzer` / `DatabaseConfig` / `DatabasePathResolver` | 当前 CleaningService 工作正常,这些抽象 WinForms 也没在 CleanerPageViewModel 真消费 — cherry-pick 但不消费(为未来 IAnalysisStore 铺路) |

---

## Decision

**Round 4 = 3 个真缺口的修补,严格按"功能匹配"原则**。WinForms 的 Operations/Analysis 抽象(IAnalysisStore / IDeleteJournal / IInstructionPlanner / IBatchExecutor)**不 cherry-pick**,因为:
1. 当前 CleanerPageViewModel 不消费它们
2. cherry-pick 它们会引入抽象但无调用方 → ADR-002 反模式(SRP 违反:抽象没有用户)
3. 真需求出现时再 cherry-pick + 消费,符合 YAGNI

### 1. 数据驱动的白名单(替换硬编码)

**当前代码**:
```csharp
// CleaningService.cs:312-320
private static readonly string[] ProtectedSegments =
{
    @"\IndexedDB\chrome-extension_",
};
public static IReadOnlyList<string> ProtectedPaths => ProtectedSegments;
private static bool IsProtected(string path) =>
    ProtectedSegments.Any(s => path.Contains(s, StringComparison.OrdinalIgnoreCase));
```

**目标代码**:
```csharp
// 注入 IFolderWhitelist
private readonly IFolderWhitelist _whitelist;
// CleaningService ctor overload
public CleaningService(..., IFolderWhitelist whitelist, ...)
{
    _whitelist = whitelist;
    ...
}
private bool IsProtected(string path) => _whitelist.IsProtected(path);
```

**数据流**:`systemWhitelist.json`(Round 2 已部署)— 含 `WindowsDrive.001..008` 8 项(盘符 / Windows / Program Files / 等)。默认 `BuiltInSystemWhitelist.Load(path)` 在 static init 时一次性 parse。

**回退策略**:`BuiltInSystemWhitelist` 是 Round 1 已 cherry-pick 的接口实现,直接 inject。`BuiltInCleanerEntries` 的加载 pattern 已验证。

### 2. 目录-优先删除顺序(ADR-003 §7)

**当前代码**:
```csharp
// CleaningService.cs:184-198
foreach (var file in result.FilesToDelete)
{
    // per-file File.Delete
    // ...
}
// REMOVESELF: inline TryPruneEmptyDirs
```

**目标代码**:
```csharp
// 把 FilesToDelete 按 IsDirectory 分两组
var directories = result.FilesToDelete.Where(/* IsDirectory == true */).ToList();
var files      = result.FilesToDelete.Where(/* IsDirectory == false */).ToList();

// 先删目录(每个目录一次性 Directory.Delete(r, true))
foreach (var dir in directories)
{
    token.ThrowIfCancellationRequested();
    IReadOnlyList<EntryInfo> entries = new[] { new EntryInfo(dir, true, false, true, 0, null) };
    var summary = await _batchRemover.DeleteAsync(entries, ...);
    // aggregate with files summary
}

// 再删文件
foreach (var file in files) { ... same as before ... }
```

**EntryInfo 来源**:当前 CleaningService 用 `_stats.GetEntry(file)` 拿 size,但 `IsDirectory` 也从 `EntryInfo.IsDirectory` 拿 — 不需新增依赖。

**回退策略**:测试期望的删除顺序变化(原本按输入顺序),新代码先目录后文件。Round 1 的 `FakeEntryStatistics` 已能 mock IsDirectory=true;Round 3 的 `CleaningServiceTests` 加 order tests 即可。

### 3. 真异步 Analyze(ADR-003 §c)

**当前代码**:
```csharp
public Task<ScanResult> AnalyzeAsync(CleanerEntry entry, IProgress<string>? progress = null, CancellationToken token = default)
    => Task.Run(() => Analyze(entry, progress, token), token);
```

**目标代码**:
```csharp
public async Task<ScanResult> AnalyzeAsync(CleanerEntry entry, IProgress<string>? progress = null, CancellationToken token = default)
    => await AnalyzeAsyncInternal(entry, progress, token);

private async Task<ScanResult> AnalyzeAsyncInternal(CleanerEntry entry, IProgress<string>? progress, CancellationToken token)
{
    // async IPathLister calls — no Task.Run needed
    // existing logic, but with await at each I/O call
}
```

**Caller 影响**:CleanerPageViewModel 已经 `await AnalyzeAsync(...)`,签名不变。无 ripple。

**回退策略**:Round 3.2-followup 的 `CleaningServiceTests.AnalyzeAsync_recurses_into_subdirectories_and_yields_files_recursively` 已用 `IPathLister` + `IEntryStatistics`,新 async 签名下继续工作。

---

## Rationale

### 为什么这 3 个是真缺口,其他是"该补"假缺口

WinForms 设计哲学是**功能与 IO 分离 + 抽象 + 数据驱动**。我们的 WPF 分支已达成:
- DI(功能分离)— ✅
- 数据驱动(BuiltInCleanerEntries.json 已用)— 部分 ✅
- 抽象(CleaningService 已组合)— ✅

剩 3 个真缺口**直接对应当前代码里的具体问题**:
- 硬编码数组 → 改 JSON,运营者就能加规则
- 删除顺序不合理 → 修代码,跑得更快+更安全
- 同步阻塞 → 改 async,UI 不冻结

其他 WinForms 抽象(IAnalysisStore / IDeleteJournal / IInstructionPlanner / IBatchExecutor)**对应 WinForms 也没消费的功能**(journal / snapshot / orchestration layer)。WinForms 自己的 CleanerPageViewModel 也没用它们 — WinForms V5 Review 标记为"future work"。我们同理:**只 pick 真用到的,不 pick "可能有用" 的**。

### 为什么不在 Round 4 cherry-pick `Winapp2Analyzer`

`Winapp2Analyzer` 的产物是 `AnalysisEntry`(IAnalysisStore 类型)。我们的 CleaningService 用 `FilesToDelete : List<string>` + `TotalBytes : long`。类型不兼容,需要适配层。

更糟的是:**Cherry-pick Winapp2Analyzer 但没人用**,违反 SRP(抽象无用户)。`FakeAnalysisStore` 在 WinForms V5 Review 里专门标了 "should be `internal` not `public`" — WinForms 自己都担心 cherry-pick 暴露太多。

**等真有 IAnalysisStore 功能需求**(journal viewer、scan diff)再 cherry-pick + 消费**。

---

## Consequences

### Positive
- 3 个真缺口对应 3 个 win:运营效率(白名单数据化)+ 运行时效率(目录优先顺序)+ UI 响应性(真异步)
- 严格不引入未用抽象,ADR-002 不违反
- 行为变化最小(白名单默认 = 当前硬编码;删除顺序更合理但最终结果一致;真异步的外部 API 不变)
- 测试增量 ~30 个,Round 3 的 fakes 全部复用

### Negative
- 目录优先顺序 = 真行为变化,UI/日志可能感知(以前删文件再删目录,现在反过来)
- 真异步化 = `Task.Run` 消失,调用方如果依赖"在另一个线程跑"的隐式行为可能变化(但 CleanerPageViewModel 已经是 `await`,签名不变)

### Neutral
- `IFolderWhitelist` 接口 Round 1 已 pick,实现 `BuiltInSystemWhitelist` 也 Round 1 已 pick — Round 4.1 只是"接通"
- 不引入 `IDeleteJournal` / `IAnalysisStore` 等新抽象 = 现状

---

## Migration status (after this commit)

| Layer | Status |
|---|---|
| FileSystem (Round 1) | ✅ |
| Data layer (Round 2) | ✅ |
| **CleaningService uses FileSystem (Round 3)** | ✅ |
| **Scanning layer (Round 4)** | ✅ (this ADR) |
| Bootstrapping + DI (Round 5) | 🟡 |
| WPF tests (Round 6) | ✅ + ongoing |

---

## Implementation plan (3 commits)

| Commit | What | Files | Tests added |
|---|------|-------|------------|
| 4.1 | `IFolderWhitelist` 注入 CleaningService;`BuiltInSystemWhitelist` 默认 ctor;删除 `ProtectedSegments` 字段 | ~5 文件 | ~6 |
| 4.2 | 目录-优先删除顺序(分组 + 先目录后文件)| ~3 文件 | ~8 |
| 4.3 | `Analyze` 真异步化(去 `Task.Run` 包装)| ~3 文件 | ~4 |

每步独立 commit、独立 build、独立测试。

---

## Out of scope (explicitly NOT done)

- ❌ `Winapp2Analyzer` cherry-pick → WinForms 自己也没消费,等有 journal feature
- ❌ `IAnalysisStore` / `IDeleteJournal` → 无 snapshot/journal feature
- ❌ `IInstructionPlanner` / `IBatchExecutor` → CleaningService 当前编排足够
- ❌ `EntryId` 复合 ID → 当前 Section/Name 作 ID 够用
- ❌ SQLite 迁移(Phase 12) → JSON append-only 够用
- ❌ Mass-folder 用 robocopy(perf 优化)— profile-first 原则
- ❌ 跨进程 journal 安全 → 单 writer 假设

每项**等到真有 feature 需求时再 cherry-pick**。

---

## Verification

- `dotnet build FluentCleaner.Wpf` → 0 errors
- `dotnet test tests/FluentCleaner.Wpf.Tests/` → 33 → ~55 个测试,全部过
- 行为变化最小:Round 4.1 默认白名单 = 旧硬编码;Round 4.2 删除顺序变化可观察;Round 4.3 公开签名不变
- 旧测试可能因顺序变化需要调整:`RobocopyBatchRemoverTests` 已验证 per-path 隔离,Round 4.2 后行为不变

---

## Next Steps

3 个 commit,每 commit 一个真 win,每 commit 行为最小化。

要按这个顺序实施吗?或者调整某个 commit 的优先级?
