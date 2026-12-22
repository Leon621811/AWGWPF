using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 主界面「耦合」页签里的流程面板：**一个大流程一张小卡片** + **开始 / 暂停 / 继续 / 停止** 操作区。
/// <list type="bullet">
/// <item>左键卡片 = 选中（蓝框），然后点「开始」运行；</item>
/// <item>**右键卡片 = 看里面的每一步（小流程）**，点哪一步就单步运行哪一步；</item>
/// <item>「暂停」= 当前这一步跑完就停住，「继续」= 从暂停处接着跑，「停止」= 整体中止（不能继续）。</item>
/// </list>
/// </summary>
public partial class CouplingFlowPanelView : UserControl
{
    private const int MaxLogLines = 200;

    private readonly StringBuilder _log = new();
    private readonly Dictionary<string, string> _buttonState = new(StringComparer.Ordinal);
    private CouplingFlowViewModel? _viewModel;
    private CancellationTokenSource? _runCts;

    /// <summary>暂停闸门：暂停时被占住，继续时释放（标准做法，不会忙等）。</summary>
    private readonly SemaphoreSlim _pauseGate = new(1, 1);

    private bool _busy;
    private bool _paused;
    private string _selectedFlowName = "";
    private CouplingFlow? _runningFlow;
    private MachineOperationLease? _operationLease;

    public CouplingFlowPanelView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) =>
        {
            var wasBusy = _busy;
            _paused = false;
            try { _pauseGate.Release(); } catch (SemaphoreFullException) { }
            CancelRun();
            if (wasBusy)
                _ = MotionStopCoordinator.StopAllImmediateAsync(emergency: false);
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _viewModel = e.NewValue as CouplingFlowViewModel;
        if (_viewModel is null)
            return;

        AppendLog($"[初始化] 已载入 {_viewModel.Flows.Count} 个流程（{CouplingFlowHub.ConfigPath}）");
        AppendLog("[操作] 左键单击卡片 → 确认后执行该流程；右键看每一步；上方「开始」跑完整条工艺链；暂停后可继续");

        // 默认选中第一个
        if (_viewModel.Flows.Count > 0 && string.IsNullOrEmpty(_selectedFlowName))
            Select(_viewModel.Flows[0]);

        RefreshButtons();
    }

    // ---------------- 选中 / 按钮状态 ----------------

    private void Select(CouplingFlowRow row)
    {
        _selectedFlowName = row.Name;
        if (_viewModel is not null)
            _viewModel.SelectedFlow = row;

        RefreshChainHint();
        SelectedText.ToolTip = row.Tooltip;

        // 点一下这个卡片就清掉它上次的完成/失败标记
        if (!_busy && _buttonState.TryGetValue(row.Name, out var state)
            && state is "done" or "failed")
        {
            _buttonState[row.Name] = "";
        }

        RefreshButtons();
    }

    /// <summary>整条工艺链：按列表顺序，跳过「停用」和「没有步骤」的流程。</summary>
    public static IReadOnlyList<CouplingFlowRow> PlanChain(IEnumerable<CouplingFlowRow> flows)
        => (flows ?? Enumerable.Empty<CouplingFlowRow>())
            .Where(f => f.Model.Enabled && f.Model.Steps.Count > 0)
            .ToList();

    /// <summary>整条链一共多少步（进度条用）。</summary>
    public static int CountChainSteps(IEnumerable<CouplingFlowRow> rows)
        => rows.Sum(r => r.Model.Steps.Count);

    private void RefreshChainHint()
    {
        if (SelectedText is null || _viewModel is null)
            return;

        var chain = PlanChain(_viewModel.Flows);
        var steps = CountChainSteps(chain);
        var selected = _viewModel.Flows.FirstOrDefault(f =>
            string.Equals(f.Name, _selectedFlowName, StringComparison.Ordinal));

        SelectedText.Text = $"工艺链：{chain.Count} 个流程 / {steps} 步" +
                            (selected is null ? "" : $"　（已选：{selected.Name}）");
    }

    private void SetButtonState(string flowName, string state)
    {
        _buttonState[flowName] = state;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        if (FlowList is null)
            return;

        foreach (var button in FindButtons(FlowList))
        {
            if (button.DataContext is not CouplingFlowRow row)
                continue;

            var state = _buttonState.TryGetValue(row.Name, out var s) ? s : "";
            var isSelected = string.Equals(row.Name, _selectedFlowName, StringComparison.Ordinal);

            // 优先级：running > paused > failed/done > selected
            var tag = state is "running" or "paused" or "done" or "failed"
                ? state
                : isSelected ? "selected" : "";
            button.Tag = tag;

            button.IsEnabled = !_busy || ReferenceEquals(_runningFlow, row.Model);
        }

        if (BtnPause is not null)
            BtnPause.IsEnabled = _busy && !_paused;
        if (BtnResume is not null)
            BtnResume.IsEnabled = _busy && _paused;
        if (BtnStart is not null)
            BtnStart.IsEnabled = !_busy && _viewModel is not null && _viewModel.Flows.Count > 0;
    }

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button)
                yield return button;

            foreach (var grand in FindButtons(child))
                yield return grand;
        }
    }

    // ---------------- 左键：选中并确认执行 ----------------

    private async void FlowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { DataContext: CouplingFlowRow row })
            return;

        Select(row);
        await ConfirmAndRunCardAsync(row);
    }

    /// <summary>左键单击卡片后的统一确认入口：确认后只运行这张卡片对应的流程。</summary>
    private async Task ConfirmAndRunCardAsync(CouplingFlowRow row)
    {
        var flow = row.Model;
        if (!flow.Enabled)
        {
            ShowInfo($"流程「{row.Name}」已停用，不能执行。请先在「流程设置」中启用。");
            return;
        }

        if (flow.IsEmpty)
        {
            ShowInfo($"流程「{row.Name}」还没有配置步骤。请先到「流程设置」中添加步骤。");
            return;
        }

        if (MotionHub.IsEmergencyStop)
        {
            ShowInfo("软件急停已生效，请先点「急停复位」。");
            return;
        }

        const int previewCount = 8;
        var preview = string.Join("\n",
            flow.Steps.Take(previewCount).Select((step, index) => $"{index + 1}. {StepTitle(step)}"));
        if (flow.Steps.Count > previewCount)
            preview += $"\n… 另有 {flow.Steps.Count - previewCount} 步";

        var message =
            $"确认执行流程「{row.Name}」？\n\n" +
            preview +
            $"\n\n共 {flow.Steps.Count} 步。点击“是”后立即开始；执行期间可暂停或停止。";
        if (!ConfirmDialog(message, "确认执行流程"))
        {
            AppendLog($"已取消执行流程「{row.Name}」");
            return;
        }

        await RunFlowAsync(flow);
    }

    // ---------------- 操作区：开始 / 暂停 / 继续 / 停止 ----------------

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || _busy)
            return;

        // 「开始」= 按卡片顺序跑完整条工艺链（所有大流程）
        var chain = PlanChain(_viewModel.Flows);
        if (chain.Count == 0)
        {
            ShowInfo("没有可执行的流程（要么没有流程，要么都停用了/没有步骤）。\n\n点「流程设置...」检查一下。");
            return;
        }

        var lines = new List<string>();
        var total = 0;
        for (var i = 0; i < chain.Count; i++)
        {
            var r = chain[i];
            total += r.Model.Steps.Count;
            lines.Add($"{i + 1}. {r.Name}（{r.Model.Steps.Count} 步）");
        }

        var skipped = _viewModel.Flows.Count - chain.Count;
        var skipNote = skipped > 0
            ? $"\n（另有 {skipped} 个流程停用或没有步骤，已跳过）"
            : "";

        if (!ConfirmDialog($"即将按顺序执行整条工艺链：{chain.Count} 个大流程 / 共 {total} 步\n" +
                           string.Join("\n", lines) + skipNote +
                           "\n\n会真的动机构/通断 IO，确认现场安全后继续？", "开始（整条工艺链）"))
            return;

        await RunChainAsync(chain);
    }

    private void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy || _paused)
            return;

        _paused = true;
        try { _pauseGate.Wait(0); } catch (SemaphoreFullException) { }

        if (_runningFlow is not null)
            SetButtonState(_runningFlow.Name, "paused");

        StatusBlock.Text = "已暂停：当前这一步执行完就停住，点「继续」接着跑";
        AppendLog("… 暂停（当前步骤执行完后停住）");
        RefreshButtons();
    }

    private void BtnResume_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy || !_paused)
            return;

        _paused = false;
        try { _pauseGate.Release(); } catch (SemaphoreFullException) { }

        if (_runningFlow is not null)
            SetButtonState(_runningFlow.Name, "running");

        StatusBlock.Text = "继续执行…";
        AppendLog("▶ 继续执行");
        RefreshButtons();
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
            return;

        _paused = false;
        try { _pauseGate.Release(); } catch (SemaphoreFullException) { }

        AppendLog("■ 停止请求（正在取消流程并立即停轴）");
        CancelRun();
        var stop = await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(true);
        AppendLog(stop.Success ? "■ " + stop.Message : "!!! " + stop.Message);
        if (!stop.Success)
            ShowInfo("停止未完全确认，请立即拍硬件急停。\n\n" + stop.Message);
    }

    private void CancelRun()
    {
        try
        {
            if (_runCts is { IsCancellationRequested: false })
                _runCts.Cancel();
        }
        catch
        {
            // 取消失败不影响界面
        }
    }

    /// <summary>暂停时在这里等：继续（释放闸门）或停止（取消）都会让它返回。</summary>
    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        if (!_paused)
            return;

        ct.ThrowIfCancellationRequested();
        await _pauseGate.WaitAsync(ct).ConfigureAwait(true);
        _pauseGate.Release();   // 把闸门还原，供下次暂停使用
    }

    // ---------------- 右键：看小流程 ----------------

    private void FlowButton_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { DataContext: CouplingFlowRow row } button)
            return;

        button.ContextMenu = BuildStepMenu(row);
    }

    /// <summary>构造「这个流程里每一步」的右键菜单（公开出来便于自测）。</summary>
    public ContextMenu? BuildStepMenu(CouplingFlowRow row)
    {
        if (_viewModel is null || row is null)
            return null;

        var flow = row.Model;
        var menu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint,
            FontSize = 12
        };

        menu.Items.Add(new MenuItem
        {
            Header = $"{row.Name} · 共 {flow.Steps.Count} 步",
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold
        });
        menu.Items.Add(new Separator());

        if (flow.Steps.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "（这个流程还没有步骤）", IsEnabled = false });
        }
        else
        {
            for (var i = 0; i < flow.Steps.Count; i++)
            {
                var index = i;
                var step = flow.Steps[i];
                var item = new MenuItem
                {
                    Header = $"{i + 1}. {StepTitle(step)}",
                    ToolTip = step.Info.Hint,
                    IsEnabled = !_busy && flow.Enabled
                };
                item.Click += async (_, _) => await RunSingleStepAsync(flow, index);
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());

            // 从这张卡开始，把后面的大流程一起跑完（整条链的后半段）
            var fromHere = new MenuItem { Header = "从这张卡开始跑整条工艺链", IsEnabled = !_busy };
            fromHere.Click += async (_, _) =>
            {
                var all = PlanChain(_viewModel.Flows);
                var start = all.ToList().FindIndex(f => string.Equals(f.Name, row.Name, StringComparison.Ordinal));
                if (start < 0)
                    start = 0;

                var part = all.Skip(start).ToList();
                var total = CountChainSteps(part);
                if (!ConfirmDialog($"从「{row.Name}」开始，按顺序执行后面的 {part.Count} 个流程共 {total} 步：\n" +
                                   string.Join("\n", part.Select((r, i) => $"{i + 1}. {r.Name}（{r.Model.Steps.Count} 步）")) +
                                   "\n\n确认？", "从这张卡开始跑整条链"))
                    return;

                await RunChainAsync(part);
            };
            menu.Items.Add(fromHere);

            var onlyThis = new MenuItem { Header = $"只运行这张卡（{flow.Steps.Count} 步）", IsEnabled = !_busy };
            onlyThis.Click += async (_, _) =>
            {
                Select(row);
                await ConfirmAndRunCardAsync(row);
            };
            menu.Items.Add(onlyThis);
        }

        menu.Items.Add(new Separator());
        var runAll = new MenuItem { Header = "运行整条工艺链（所有流程）", IsEnabled = !_busy };
        runAll.Click += async (_, _) =>
        {
            var all = PlanChain(_viewModel.Flows);
            if (!ConfirmDialog($"按顺序执行整条工艺链：{all.Count} 个流程 / 共 {CountChainSteps(all)} 步，确认？",
                    "运行整条工艺链"))
                return;

            await RunChainAsync(all);
        };
        menu.Items.Add(runAll);

        menu.Opened += (_, _) =>
        {
            menu.Opacity = 0;
            menu.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        };

        return menu;
    }



    private static string StepTitle(CouplingFlowStep step)
    {
        var parts = new[] { step.Param1, step.Param2, step.Param3 }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();
        var args = parts.Length == 0 ? "" : "  " + string.Join(" / ", parts);
        return step.Info.Name + args;
    }

    // ---------------- 执行（支持暂停/继续） ----------------

    /// <summary>
    /// 执行整条工艺链：按顺序一个大流程接一个大流程，每个大流程内部一步一步走。
    /// 暂停/继续/停止在**每一步之间**生效（不会半路截断动作）。
    /// </summary>
    private async Task RunChainAsync(IReadOnlyList<CouplingFlowRow> chain)
    {
        if (chain.Count == 0)
            return;

        var totalSteps = CountChainSteps(chain);
        var first = chain[0];
        if (!BeginRun(first.Model, $"开始执行整条工艺链（{chain.Count} 个流程 / {totalSteps} 步）…"))
            return;

        AppendLog($"=== 开始执行整条工艺链：{chain.Count} 个流程 / {totalSteps} 步 ===");
        foreach (var r in chain)
            AppendLog($"   · {r.Name}（{r.Model.Steps.Count} 步）");

        var stepDone = 0;

        try
        {
            for (var f = 0; f < chain.Count; f++)
            {
                var row = chain[f];
                var flow = row.Model;

                await WaitWhilePausedAsync(_runCts!.Token).ConfigureAwait(true);
                _runCts.Token.ThrowIfCancellationRequested();

                _runningFlow = flow;
                SetButtonState(flow.Name, "running");
                AppendLog($"--- 大流程 {f + 1}/{chain.Count}：「{row.Name}」（{flow.Steps.Count} 步）---");
                StatusBlock.Text = $"大流程 {f + 1}/{chain.Count}「{row.Name}」…";

                for (var i = 0; i < flow.Steps.Count; i++)
                {
                    await WaitWhilePausedAsync(_runCts!.Token).ConfigureAwait(true);
                    _runCts.Token.ThrowIfCancellationRequested();

                    var index = i;
                    var step = flow.Steps[i];

                    RunProgress.Value = totalSteps > 0
                        ? Math.Clamp(100.0 * stepDone / totalSteps, 0, 100)
                        : 0;
                    StepText.Text = $"{stepDone + 1}/{totalSteps}";
                    StatusBlock.Text = $"大流程 {f + 1}/{chain.Count}「{row.Name}」· " +
                                       $"第 {i + 1}/{flow.Steps.Count} 步：{StepTitle(step)}";
                    AppendLog($"{stepDone + 1}/{totalSteps}  [{row.Name}] {i + 1}. {StepTitle(step)}");

                    var result = await CouplingFlowRunner.RunStepAsync(flow, index, Confirm, _runCts.Token)
                        .ConfigureAwait(true);

                    stepDone++;
                    AppendLog($"{(result.Success ? "完成" : "失败")} [{row.Name}] 第 {i + 1} 步：{result.Message}");

                    if (!result.Success)
                    {
                        SetButtonState(flow.Name, "failed");
                        StatusBlock.Text = $"「{row.Name}」第 {i + 1} 步失败：{result.Message}";
                        AppendLog($"!!! 整条链在「{row.Name}」第 {i + 1} 步停止");
                        return;
                    }
                }

                // 这个大流程整体完成
                SetButtonState(flow.Name, "done");
                AppendLog($"=== 大流程 {f + 1}/{chain.Count}「{row.Name}」完成 ===");
            }

            RunProgress.Value = 100;
            StatusBlock.Text = $"整条工艺链执行完成：{chain.Count} 个流程 / {totalSteps} 步";
            AppendLog("=== 整条工艺链执行完成 ===");
        }
        catch (OperationCanceledException)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(true);
            if (_runningFlow is not null)
                SetButtonState(_runningFlow.Name, "");

            StatusBlock.Text = "已停止";
            AppendLog("=== 已停止（停止后要重新点「开始」） ===");
        }
        catch (Exception ex)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(true);
            if (_runningFlow is not null)
                SetButtonState(_runningFlow.Name, "failed");

            StatusBlock.Text = $"异常：{ex.Message}";
            AppendLog($"!!! 异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>只跑一个大流程的全部步骤（右键「运行整个流程」用）。</summary>
    private async Task RunFlowAsync(CouplingFlow flow, int startIndex = 0)
    {
        if (!BeginRun(flow, startIndex > 0 ? $"从第 {startIndex + 1} 步开始…" : "开始执行…"))
            return;

        AppendLog(startIndex > 0
            ? $"=== 从第 {startIndex + 1} 步开始执行「{flow.Name}」（共 {flow.Steps.Count} 步） ==="
            : $"=== 开始执行「{flow.Name}」（{flow.Steps.Count} 步） ===");

        try
        {
            for (var i = startIndex; i < flow.Steps.Count; i++)
            {
                await WaitWhilePausedAsync(_runCts!.Token).ConfigureAwait(true);
                _runCts.Token.ThrowIfCancellationRequested();

                var index = i;
                var step = flow.Steps[i];
                RunProgress.Value = Math.Clamp(100.0 * (i + 1) / flow.Steps.Count, 0, 100);
                StepText.Text = $"{i + 1}/{flow.Steps.Count}";
                StatusBlock.Text = $"第 {i + 1}/{flow.Steps.Count} 步：{StepTitle(step)}";
                AppendLog($"{i + 1}/{flow.Steps.Count}  {StepTitle(step)}");

                var result = await CouplingFlowRunner.RunStepAsync(flow, index, Confirm, _runCts.Token)
                    .ConfigureAwait(true);

                AppendLog($"{(result.Success ? "完成" : "失败")} 第 {i + 1} 步：{result.Message}");

                if (!result.Success)
                {
                    SetButtonState(flow.Name, "failed");
                    StatusBlock.Text = $"第 {i + 1} 步失败：{result.Message}";
                    return;
                }
            }

            SetButtonState(flow.Name, "done");
            StatusBlock.Text = $"流程「{flow.Name}」执行完成";
            AppendLog($"=== 完成：流程「{flow.Name}」{flow.Steps.Count} 步 ===");
        }
        catch (OperationCanceledException)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(true);
            SetButtonState(flow.Name, "");
            StatusBlock.Text = "已停止";
            AppendLog("=== 已停止（停止后要重新点「开始」） ===");
        }
        catch (Exception ex)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(true);
            SetButtonState(flow.Name, "failed");
            StatusBlock.Text = $"异常：{ex.Message}";
            AppendLog($"!!! 异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            EndRun();
        }
    }

    private async Task RunSingleStepAsync(CouplingFlow flow, int index)
    {

        var step = flow.Steps[index];
        if (!ConfirmDialog($"单步执行第 {index + 1} 步：\n{step.Describe()}\n\n确认后执行这一步？", "单步运行"))
            return;

        if (!BeginRun(flow, $"单步执行第 {index + 1} 步…"))
            return;

        AppendLog($"=== 单步：第 {index + 1}/{flow.Steps.Count} 步 {StepTitle(step)} ===");

        try
        {
            RunProgress.Value = 0;
            StepText.Text = $"{index + 1}/{flow.Steps.Count}";

            var result = await CouplingFlowRunner.RunStepAsync(flow, index, Confirm, _runCts!.Token)
                .ConfigureAwait(true);

            if (result.Success)
            {
                SetButtonState(flow.Name, "done");
                StatusBlock.Text = $"第 {index + 1} 步完成";
                AppendLog($"=== 单步完成：{result.Message} ===");
            }
            else
            {
                SetButtonState(flow.Name, "failed");
                StatusBlock.Text = $"第 {index + 1} 步失败：{result.Message}";
                AppendLog($"!!! 单步失败：{result.Message}");
            }
        }
        catch (OperationCanceledException)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(true);
            SetButtonState(flow.Name, "");
            StatusBlock.Text = "已停止";
            AppendLog("=== 单步已停止 ===");
        }
        catch (Exception ex)
        {
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(true);
            SetButtonState(flow.Name, "failed");
            AppendLog($"!!! 单步异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            EndRun();
        }
    }

    private bool BeginRun(CouplingFlow flow, string status)
    {
        if (_busy || _viewModel is null)
            return false;

        if (MotionHub.IsEmergencyStop)
        {
            ShowInfo("软件急停已生效，请先点「急停复位」。");
            return false;
        }

        if (!MachineOperationCoordinator.TryAcquire("耦合流程", MachineOperationKind.Automation,
                out _operationLease, out var busyReason))
        {
            ShowInfo(busyReason);
            return false;
        }

        _runCts = new CancellationTokenSource();
        _busy = true;
        _paused = false;
        _runningFlow = flow;

        try { _pauseGate.Release(); } catch (SemaphoreFullException) { }   // 保证闸门初始是开的
        RunProgress.Value = 0;
        StepText.Text = "";
        StatusBlock.Text = status;
        BtnStop.IsEnabled = true;
        BtnPause.IsEnabled = true;
        BtnResume.IsEnabled = false;
        SetButtonState(flow.Name, "running");
        RefreshButtons();
        return true;
    }

    private void EndRun()
    {
        _busy = false;
        _paused = false;
        _runCts?.Dispose();
        _runCts = null;
        _operationLease?.Dispose();
        _operationLease = null;

        if (_runningFlow is not null && _buttonState.TryGetValue(_runningFlow.Name, out var state)
            && state == "running")
        {
            _buttonState[_runningFlow.Name] = "";
        }

        _runningFlow = null;

        BtnStop.IsEnabled = false;
        BtnPause.IsEnabled = false;
        BtnResume.IsEnabled = false;
        StepText.Text = "";
        RunProgress.Value = 0;
        RefreshButtons();
    }

    // ---------------- 其它按钮 ----------------

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CouplingFlowHub.Reload();
            _viewModel?.Reload();
            _buttonState.Clear();
            _selectedFlowName = "";
            if (_viewModel is { Flows.Count: > 0 })
                Select(_viewModel.Flows[0]);

            RefreshButtons();
            AppendLog($"[刷新] 已重新载入 {_viewModel?.Flows.Count ?? 0} 个流程");
        }
        catch (Exception ex)
        {
            AppendLog($"!!! 刷新失败：{ex.Message}");
        }
    }

    private void BtnOpenSettings_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        var window = new CouplingFlowWindow();
        if (owner is not null)
            window.Owner = owner;

        window.ShowDialog();

        try
        {
            CouplingFlowHub.Reload();
            _viewModel?.Reload();
            _buttonState.Clear();
            _selectedFlowName = "";
            if (_viewModel is { Flows.Count: > 0 })
                Select(_viewModel.Flows[0]);

            RefreshButtons();
            AppendLog($"[刷新] 流程设置已关闭，重新载入 {_viewModel?.Flows.Count ?? 0} 个流程");
        }
        catch (Exception ex)
        {
            AppendLog($"!!! 重新载入流程失败：{ex.Message}");
        }
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(FlowLog.Path))
                FlowLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(FlowLog.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowInfo($"打开日志失败：{ex.Message}\n\n路径：{FlowLog.Path}");
        }
    }

    // ---------------- 对话框 / 日志 ----------------

    private bool Confirm(string text)
    {
        var ok = MessageBox.Show(Window.GetWindow(this) ?? (Window)null!, text, "流程确认",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
        AppendLog($"[确认] {text} → {(ok ? "继续" : "取消")}");
        return ok;
    }

    private bool ConfirmDialog(string text, string title)
        => MessageBox.Show(Window.GetWindow(this) ?? (Window)null!, text, title,
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private void ShowInfo(string text)
        => MessageBox.Show(Window.GetWindow(this) ?? (Window)null!, text, "耦合流程",
            MessageBoxButton.OK, MessageBoxImage.Information);

    private void AppendLog(string line)
    {
        _log.Append('[').Append(DateTime.Now.ToString("HH:mm:ss")).Append("] ").AppendLine(line);

        var lines = _log.ToString().Split('\n');
        if (lines.Length > MaxLogLines)
        {
            _log.Clear();
            _log.AppendLine(string.Join('\n', lines.Skip(lines.Length - MaxLogLines)));
        }

        LogBox.Text = _log.ToString();
        LogBox.ScrollToEnd();
    }
}
