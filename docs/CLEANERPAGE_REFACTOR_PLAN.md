# CleanerPage 模块化 Refactor 计划

> **状态**: 草案 (2026-08-10)
> **分支**: `feature/wpf-ui`
> **基线**: commit `4efc1b5 Phase 4 (final): CleanerPage WPF port`
> **目标**: 把 CleanerPage.xaml.cs 里的业务逻辑分模块抽到 VM/Service,行为零变化
> **ADR**: [`ADR-002-mvvm-strictness.md`](ADR-002-mvvm-strictness.md)(分层规则)+ [`WPF_MVVM_GUIDELINES.md`](WPF_MVVM_GUIDELINES.md)(代码-behind 禁做的事)

---

## 为什么 refactor 而不是重写

当前 `4efc1b5` commit 把整个 462 行的 WinUI CleanerPage 一次性移植到 WPF。XAML 形状和事件接线是对的(构建 0 错误 0 警告,153 测试过),但 370 行 code-behind 里**混杂了**:

- **OS API 调用**:`Process.GetProcessesByName("chrome")` 等
- **UI 抽象 API**:`MessageBox.Show` 三处
- **持久化 mutation**:`AppSettings.Instance.GlobalExclusions.Add(...)`
- **菜单构造**:`BuildMenu(...)` 60 行 code-behind
- **Hover 效果**:`MouseEnter`/`MouseLeave` 切 Opacity
- **业务流编排**:`RunCleaner_Click` 检查浏览器 → 检查警告 → 执行命令

按 [`ADR-002-mvvm-strictness.md`](ADR-002-mvvm-strictness.md),这些都属于 ViewModel 或 Service 层。

**策略选择**:不回退大 commit,而是把 `4efc1b5` 当作 **"完整 UI 快照"** —— 它展示了所有功能的最终形状,只是实现位置不对。后续 commit 一个 module 一个 module 把逻辑搬到正确的层。

### 这种策略的好处

| 维度 | 收益 |
|---|---|
| **可运行性** | 任意中间 commit 都能跑出"完整但粗糙"的 UI;不会因半成品状态跑不起来 |
| **Review** | 每个 commit 都是 "delete X, add Y" 净减;reviewer 一眼确认行为不变 |
| **回滚** | 单个 module 出问题,`git revert` 一个 commit 即可,不影响其他 7 个 |
| **测试** | 每个 module 抽到 VM/Service 后,可补单元测试;无需重启应用验证 |

---

## 总体顺序与依赖

```
                ┌─ Commit 1: Browser detection service ─┐
                │                                       │
                ├─ Commit 2: Dialog service ────────────�
                │                                       │  独立层
  基础设施 ◀────┼─ Commit 4: Hover → XAML DataTrigger ─┤  先做完
                │                                       │
                ├─ Commit 7: DetailList 交互 ──────────┤
                │                                       │
                ├─ Commit 3: Global exclusions VM cmd ─┤
                │                                       │  中间层
  业务流 ◀─────┼─ Commit 5: 菜单 → VM PageAction ─────�  串联
                │                                       │
                ├─ Commit 8: IPageActions → VM ────────┤
                │                                       │
                └─ Commit 6: RunCleaner 编排 → VM cmd ─┘  编排
```

依赖关系:
- Commit 6 依赖 1, 2, 3, 7(检查浏览器、对话框、排除命令、explorer)
- Commit 8 依赖 5(菜单 PageAction 模式)
- Commit 5 独立,只需要 VM 暴露 `PageAction` 列表
- Commit 1, 2, 4, 7 完全独立,可以并行或乱序

---

## 8 个 Module 详细计划

### Module 1 — Browser detection service

**位置**: `FluentCleaner.Wpf/Services/IBrowserDetectionService.cs` + `BrowserDetectionService.cs`

**接口**:
```csharp
public interface IBrowserDetectionService
{
    IReadOnlyList<string> GetRunning(IEnumerable<int> langSecRefs);
}

public record BrowserInfo(string ProcessName, string DisplayName, int[] LangSecRefs);
```

**抽离的内容**(从 CleanerPage.xaml.cs):
- 第 208-216 行的 `KnownBrowsers` 静态数组
- 第 218-247 行的 `CheckRunningBrowsersAsync` 方法体

**预期变化**:
- 新增 2 个 .cs 文件(~50 行)
- CleanerPage.xaml.cs 减少 ~30 行
- CleanerPage 构造时 `BrowserDetectionService = new()`

**验证**:
- 应用启动 → CleanerPage → 选中浏览器项 → 点 Run Cleaner → 浏览器警告对话框仍弹(行为不变)
- `dotnet build` 0 错误 0 警告

**风险**:低。`KnownBrowsers` 是纯数据,逻辑只是 `Process.GetProcessesByName`。

---

### Module 2 — Dialog service

**位置**: `FluentCleaner.Wpf/Services/IDialogService.cs` + `MessageBoxDialogService.cs`

**接口**:
```csharp
public enum DialogSeverity { Info, Warning, Error, Question }

public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message, DialogSeverity severity);
}
```

**抽离的内容**:
- `CheckRunningBrowsersAsync` 中的 `MessageBox.Show(... MessageBoxButton.YesNo, MessageBoxImage.Warning)`
- `ConfirmWarningsAsync` 中的 `MessageBox.Show(... MessageBoxButton.YesNo, MessageBoxImage.Warning)`
- AI explanation dialog(Window + ShowDialog + 异步填答案)— **暂留**在 CleanerPage,Phase 后续做

**预期变化**:
- 新增 2 个 .cs 文件(~40 行)
- CleanerPage.xaml.cs 减少 ~40 行

**验证**:
- 选中浏览器项 → Run Cleaner → 弹"Google Chrome is running"对话框(行为一致)
- 选中带 Warning 的项 → Run Cleaner → 弹警告对话框

**风险**:低。`MessageBox.Show` 是同步 API,`Task<bool>` 包装即可。

**注**:Severity 用自定 enum 而不是 `MessageBoxImage`,保持接口平台无关。

---

### Module 3 — Global exclusions VM command

**位置**: `CleanerPageViewModel.cs` 加 `AddGlobalExclusionCommand`

**新增**:
```csharp
[RelayCommand]
private void AddGlobalExclusion((string Path, ExclusionKind Kind) arg)
{
    // 复用原 AddGlobalExclusion 逻辑,加 [NotifyCanExecuteChangedFor] / 状态更新
}

public enum ExclusionKind { File, Folder }
```

**抽离的内容**(从 CleanerPage.xaml.cs):
- `ExcludeFile_Click`(86-96)
- `ExcludeFolder_Click`(99-108)
- `AddGlobalExclusion` helper(110-119)

**View 侧**:
- DetailList 的 ContextMenu `Click="ExcludeFile_Click"` → `Command="{Binding DataContext.AddGlobalExclusionCommand, RelativeSource={RelativeSource AncestorType=UserControl}}"`
- 需要传 `(path, kind)` 参数

**预期变化**:
- VM 加 ~25 行
- CleanerPage.xaml.cs 减少 ~30 行
- CleanerPage.xaml 调整 ContextMenu 绑定

**验证**:
- 在 Detail list 右键文件路径 → "Exclude file" → 状态栏显示"Excluded file: ..."
- 全局排除 list 实际添加

**风险**:中。`AppSettings.Instance.GlobalExclusions` 是全局单例,VM 改它仍是 singleton mutation,不算完美解耦。Round 2 cherry-pick JsonSettingsStore 时再做真正的依赖反转。

---

### Module 4 — Hover effects via XAML DataTrigger

**位置**: `CleanerPage.xaml`(无 code-behind 改动)

**抽离的内容**(从 CleanerPage.xaml.cs):
- `CatHeader_MouseEnter` / `CatHeader_MouseLeave`(282-286)
- `EntryRow_MouseEnter` / `EntryRow_MouseLeave`(288-292)
- `SetMenuButtonOpacity` static helper(294-299)

**新 XAML**:
```xml
<Grid HorizontalAlignment="Stretch">
    <Grid.Style>
        <Style TargetType="Grid">
            <Style.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                    <Setter Property="Background" Value="Transparent" />
                </Trigger>
            </Style.Triggers>
        </Style>
    </Grid.Style>
    <!-- ... -->
    <Button Opacity="0">
        <Button.Style>
            <Style TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
                <Style.Triggers>
                    <DataTrigger Binding="{Binding IsMouseOver, RelativeSource={RelativeSource AncestorType=Grid}}"
                                Value="True">
                        <Setter Property="Opacity" Value="1" />
                    </DataTrigger>
                </Style.Triggers>
            </Style>
        </Button.Style>
    </Button>
</Grid>
```

**预期变化**:
- XAML 加 12 行(每个 trigger)
- CleanerPage.xaml.cs 减少 ~25 行

**验证**:
- 鼠标移到 category header → [...] 按钮淡入
- 鼠标移开 → 淡出

**风险**:极低。XAML 触发器是 WPF 标准模式。

---

### Module 5 — Dropdown 菜单 via VM PageAction

**位置**: `FluentCleaner.Wpf/ViewModels/CleanerCategoryViewModel.cs` + `CleanerEntryViewModel.cs` + `Resources/AppResources.xaml`

**抽离的内容**(从 CleanerPage.xaml.cs):
- `CatActions_Click`(218-234,17 行)
- `EntryActions_Click`(236-247,12 行)
- `BuildMenu` static helper(249-262,14 行)

**VM 侧**:
```csharp
// 在 CleanerCategoryViewModel 构造里:
Actions = new ObservableCollection<PageAction>
{
    new(ResourceService.Get("MenuSelectAll"),      () => SelectAllCommand.Execute(null)),
    new(ResourceService.Get("MenuSelectNone"),     () => SelectNoneCommand.Execute(null)),
    new(ResourceService.Get("MenuSelectDefaults"), () => SelectDefaultsCommand.Execute(null)),
    new("", null, IsEnabled: false),  // separator
    new(ResourceService.Get("MenuAnalyzeCategory"),() => AnalyzeCategoryRequested?.Invoke(this)),
    new(ResourceService.Get("MenuCleanCategory"),  () => CleanCategoryRequested?.Invoke(this)),
};

public event Action<CleanerCategoryViewModel>? AnalyzeCategoryRequested;
public event Action<CleanerCategoryViewModel>? CleanCategoryRequested;
```

CleanerPage 订阅 VM 的事件,转发到 `AnalyzeCategoryAsync(vm)` / `CleanCategoryAsync(vm)`。

**View 侧**:
- XAML 用 `Button.ContextMenu = {Binding Actions}` 或共享 `PageActionMenuStyle`(在 AppResources.xaml 里定义)
- `PageActionMenuStyle` 把 `PageAction` 渲染成 `MenuItem`,自动 wire Click

**预期变化**:
- VM 改造 ~60 行(2 个 VM)
- CleanerPage.xaml.cs 减少 ~60 行
- AppResources.xaml 加 ~20 行共享样式

**验证**:
- category header 点 [...] → 6 项菜单弹出
- 点 "Select all" → 该 category 下所有 entry 勾选
- 点 "Analyze category" → 该 category 进入扫描

**风险**:高。涉及:
- VM 暴露 `PageAction` 列表的设计(是否污染 ViewModel 抽象?)
- XAML `PageAction → MenuItem` 的模板/转换器
- 事件转发是否优雅(还是直接 `Command` 绑定?)

**简化方案**:先用 `event` + View 端订阅;后续如果需要,改为 VM 暴露 `Command`(但需要参数传递 — VM 怎么知道是哪个 category/entry?)

---

### Module 6 — RunCleaner orchestration

**位置**: `CleanerPageViewModel.cs` 改写 `RunCleanerCommand`

**抽离的内容**(从 CleanerPage.xaml.cs):
- `RunCleaner_Click`(298-307,9 行)
- 它调用的 `CheckRunningBrowsersAsync` 和 `ConfirmWarningsAsync`

**新 VM**:
```csharp
[RelayCommand(CanExecute = nameof(CanRunCleaner))]
private async Task RunCleanerAsync()
{
    if (!await BrowserDetection.GetRunning(...).Any()) return;
    if (!await DialogService.ConfirmAsync("Browsers running", ...)) return;
    if (!await DialogService.ConfirmAsync("Warnings", ...)) return;
    // ... 真正的清理逻辑
}
```

**依赖**:Module 1, 2, 3 都得先做完。

**View 侧**:
- `<Button Command="{Binding RunCleanerCommand}" />` 不再需要 Click handler

**预期变化**:
- VM 改造 ~30 行
- CleanerPage.xaml.cs 减少 ~10 行

**风险**:中。`RunCleanerCommand` 当前是 `IAsyncRelayCommand`,改成完全 async + 多 service 调用要小心线程切换。

---

### Module 7 — DetailList 交互(双击 + 右键)

**位置**: VM `OpenInExplorerCommand` + Module 3 的排除 command

**抽离的内容**:
- `DetailList_MouseDoubleClick`(95-103,9 行)
- DetailList 的 ContextMenu(已经在 Module 3 改了部分)

**新 VM**:
```csharp
[RelayCommand]
private void OpenInExplorer(string path)
{
    if (string.IsNullOrWhiteSpace(path) || path.StartsWith("HK")) return;
    Process.Start("explorer.exe", $"/select,\"{path}\"");
}
```

**View 侧**:
- ListBox `MouseDoubleClick="..."` → 改为 `EventSetter`(在 ListBox.ItemContainerStyle 里)

**预期变化**:
- VM 加 ~10 行
- CleanerPage.xaml.cs 减少 ~10 行
- XAML 改 EventSetter

**风险**:低。`Process.Start` 是 OS API,搬到 VM 就够了。

---

### Module 8 — IPageActions 整理

**位置**: `CleanerPageViewModel.cs` 实现 `IPageActions`

**抽离的内容**(从 CleanerPage.xaml.cs):
- `BuildActions(IList<PageAction>)`(63-83,21 行)
- `IPageActions` 接口实现

**新设计**:
- CleanerPageViewModel 实现 `IPageActions`(它已经是 partial class,直接加)
- MainWindow.xaml.cs 不需要改 — 它调的是 `currentPage is IPageActions`,会找到 VM 实现

**预期变化**:
- VM 加 ~25 行
- CleanerPage.xaml.cs 减少 ~25 行
- CleanerPage 不再 `implement IPageActions`

**验证**:
- 在 CleanerPage 点主窗口 [...] → 8 项菜单(与现在一致)

**风险**:低。接口已经存在,只是换个实现者。

---

## 验证标准(每个 commit 必须满足)

1. `dotnet build FluentCleaner.Wpf -c Debug` → **0 错误 0 警告**
2. `dotnet test tests/FluentCleaner.Core.Tests/` → **153/153 通过**
3. **视觉不变**:手动启动应用,导航到 CleanerPage,逐项检查每个功能
4. **code-behind 严格减少**:每个 commit 后 `wc -l CleanerPage.xaml.cs` 数值下降

## 完成标志

全部 8 个 commit 完成时:
- CleanerPage.xaml.cs 从 370 行降到 **< 80 行**
- 只剩 `InitializeComponent` + 设计期 stub
- VM 单测覆盖率 ~95%
- 行为零变化

## 与其他路线并行

| 路线 | 状态 | 备注 |
|---|---|---|
| CleanerPage module refactor | **现在做**(8 commit) | 改 WPF 项目 |
| Round 2 cherry-pick(数据层) | 待开始 | 改 Core 项目 — 不冲突 |
| Round 3 cherry-pick + CleaningService refactor | 待开始 | 改 Core 项目 — 不冲突 |

三条路线可交错 commit,互不阻塞。

## 不在这次 refactor 里

- ❌ DI 容器(等 P1)
- ❌ AppSettings 拆接口(等 Round 2 决策)
- ❌ CleaningService 用 IPathLister(那是 Round 3,跟 CleanerPage 重构并行)
- ❌ 真实 LoadWinapp2Async 数据流(M 已写好,本路线不动)
- ❌ CleanerPageViewModel 单元测试(WPF 测试项目等 Round 6)
