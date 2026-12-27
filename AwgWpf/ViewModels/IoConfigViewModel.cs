using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using AwgWpf.Io;

namespace AwgWpf.ViewModels;

/// <summary>IO 功能表里的一行：功能名 / 类型 / 卡号 / 位号 / 有效电平 / 说明 / 测试 / 状态。</summary>
public sealed class IoConfigRow : ObservableObject
{
    private readonly IIoService _io;
    private readonly Action<string> _statusSink;

    private readonly string _key;
    private string _name;
    private IoDirection _direction;
    private int _card;
    private int _bit;
    private bool _activeLow;
    private string _note;
    private string _stateText = "—";
    private bool _testOn;

    public IoConfigRow(IoFunctionConfig config, IIoService io, Action<string> statusSink)
    {
        _io = io;
        _statusSink = statusSink;
        _key = config.Key;
        _name = config.Name;
        _direction = config.Direction;
        _card = config.Card;
        _bit = config.Bit;
        _activeLow = config.ActiveLow;
        _note = config.Note;

        TestCommand = new AsyncRelayCommand(TestAsync);
    }

    public string Key => _key;

    public IReadOnlyList<string> DirectionOptions { get; } = new[] { "输入", "输出" };

    public IReadOnlyList<int> CardOptions { get; } =
        Enumerable.Range(1, IoDefaults.MaxCard).ToArray();

    public IReadOnlyList<int> BitOptions { get; } =
        Enumerable.Range(1, IoDefaults.PointsPerCard).ToArray();

    public IReadOnlyList<string> LevelOptions { get; } = new[] { "低", "高" };

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    /// <summary>类型（输入/输出）——下拉框绑定字符串。</summary>
    public string DirectionText
    {
        get => IsOutput ? "输出" : "输入";
        set
        {
            var output = value == "输出";
            var direction = output ? IoDirection.Output : IoDirection.Input;
            if (_direction == direction)
                return;

            _direction = direction;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOutput));
            OnPropertyChanged(nameof(Channel));
            OnPropertyChanged(nameof(CanTest));
            StateText = "—";
        }
    }

    public int Card
    {
        get => _card;
        set
        {
            if (!SetProperty(ref _card, value))
                return;

            OnPropertyChanged(nameof(Channel));
            OnPropertyChanged(nameof(CanTest));
        }
    }

    public int Bit
    {
        get => _bit;
        set
        {
            if (!SetProperty(ref _bit, value))
                return;

            OnPropertyChanged(nameof(Channel));
            OnPropertyChanged(nameof(CanTest));
        }
    }

    /// <summary>有效电平（低/高）——下拉框绑定字符串。</summary>
    public string LevelText
    {
        get => _activeLow ? "低" : "高";
        set
        {
            var activeLow = value != "高";
            if (_activeLow == activeLow)
                return;

            _activeLow = activeLow;
            OnPropertyChanged();
        }
    }

    public string Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }

    /// <summary>最近一次测试/刷新的状态文本。</summary>
    public string StateText
    {
        get => _stateText;
        private set => SetProperty(ref _stateText, value);
    }

    /// 是否Output。
    public bool IsOutput => _direction == IoDirection.Output;

    public bool IsConfigured
        => _card is >= 1 and <= IoDefaults.MaxCard && _bit is >= 1 and <= IoDefaults.PointsPerCard;

    /// <summary>IIoService 通道号（1~48）；未配置时为 0。</summary>
    public int Channel => IsConfigured ? (_card - 1) * IoDefaults.PointsPerCard + _bit : 0;

    /// 是否可以Test（用于命令 CanExecute）。
    public bool CanTest => IsConfigured;

    /// 「Test」命令。
    public ICommand TestCommand { get; }

    public async Task TestAsync()
    {
        if (!IsConfigured)
        {
            StateText = "未配置";
            _statusSink($"{Name}：未配置卡号/位号");
            return;
        }

        if (!_io.IsReady)
        {
            StateText = "未连接";
            _statusSink($"{Name}：运动控制卡未就绪（模拟模式），无法测试");
            return;
        }

        if (IsOutput)
        {
            var target = !_testOn;

            // 逻辑限位：打开某个输出前先检查条件（例如“相机不在上点胶位不允许推点胶气缸”）
            if (target)
            {
                var interlock = await Motor.AxisInterlockGuard.CheckIoOutputAsync(Name);
                if (!interlock.Allowed)
                {
                    StateText = "被逻辑限位阻止";
                    _statusSink(interlock.Reason);
                    return;
                }
            }

            // IIoService 的 on = 输出低电平（导通）；高电平有效的点要取反
            var effective = _activeLow ? target : !target;
            var result = await _io.SetOutputAsync(Channel, effective);

            if (result.Success)
            {
                ApplyOutputState(target);
                _statusSink($"{Name}（输出 卡{_card}/位{_bit}）测试：{StateText}");
            }
            else
            {
                StateText = "失败";
                _statusSink($"{Name} 测试失败：{result.Message}");
            }

            return;
        }

        var read = await _io.ReadInputAsync(Channel);
        if (read.Success)
        {
            ApplyInputRaw(read.Value);
            _statusSink($"{Name}（输入 卡{_card}/位{_bit}）状态：{StateText}");
        }
        else
        {
            StateText = "失败";
            _statusSink($"{Name} 读取失败：{read.Message}");
        }
    }

    /// <summary>轮询回填：输入原始电平（0=低，1=高）。</summary>
    public void ApplyInputRaw(int rawHigh)
    {
        var active = _activeLow ? rawHigh == 0 : rawHigh == 1;
        StateText = $"{(rawHigh == 0 ? "低" : "高")} · {(active ? "有效" : "无效")}";
    }

    /// <summary>轮询回填：输出逻辑状态（已按有效电平换算）。</summary>
    public void ApplyOutputState(bool logicalOn)
    {
        _testOn = logicalOn;
        StateText = logicalOn ? "ON" : "OFF";
    }

    public void MarkUnconfigured() => StateText = "未配置";

    public IoFunctionConfig ToConfig() => new()
    {
        Key = _key,
        Name = Name.Trim(),
        Direction = _direction,
        Card = _card,
        Bit = _bit,
        ActiveLow = _activeLow,
        Note = Note.Trim(),
        Enabled = true
    };
}

/// <summary>
/// IO 功能表 ViewModel：加载/保存 Configuration\IO.ini、逐行测试、从旧 Setting.INI 导入、
/// 以及按卡读取掩码定时刷新状态。
/// </summary>
public sealed class IoConfigViewModel : ObservableObject
{
    private readonly IIoService _io;
    private readonly IoConfigStore _store;
    private readonly DispatcherTimer _poll;

    private IoConfigRow? _selectedRow;
    private string _statusText = "";
    private int _refreshBusy;
    private bool _pollingStopped;

    public IoConfigViewModel(IIoService io, IoConfigStore store)
    {
        _io = io;
        _store = store;

        AddCommand = new RelayCommand(Add);
        DeleteCommand = new RelayCommand(Delete, () => SelectedRow is not null);
        SaveCommand = new RelayCommand(Save);
        ReloadCommand = new RelayCommand(Load);
        ImportLegacyCommand = new RelayCommand(ImportLegacy);
        RefreshStatesCommand = new AsyncRelayCommand(() => RefreshStatesAsync(updateStatus: true));

        Load();

        _poll = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _poll.Tick += async (_, _) => await RefreshStatesAsync(updateStatus: false);
        _poll.Start();
    }

    public ObservableCollection<IoConfigRow> Rows { get; } = new();

    public string ConfigPath => _store.Path;

    public IoConfigRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
                OnPropertyChanged(nameof(HasSelection));
        }
    }

    /// 是否有Selection。
    public bool HasSelection => SelectedRow is not null;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// 「Add」命令。
    public ICommand AddCommand { get; }
    /// 「Delete」命令。
    public ICommand DeleteCommand { get; }
    /// 「Save」命令。
    public ICommand SaveCommand { get; }
    /// 「Reload」命令。
    public ICommand ReloadCommand { get; }
    /// 「ImportLegacy」命令。
    public ICommand ImportLegacyCommand { get; }
    /// 「RefreshStates」命令。
    public ICommand RefreshStatesCommand { get; }

    /// 加载数据。
    public void Load()
    {
        var existed = File.Exists(ConfigPath);
        var configs = _store.Load();

        Rows.Clear();
        foreach (var config in configs)
            Rows.Add(new IoConfigRow(config, _io, AppendStatus));

        SelectedRow = Rows.FirstOrDefault();

        if (existed)
        {
            AppendStatus($"已从 IO.ini 加载 {Rows.Count} 个 IO 功能（{ConfigPath}）");
            return;
        }

        // 首次没有 IO.ini：把默认功能表（含旧 Setting.INI 导入，如有）立即落盘，
        // 之后每次打开都以 IO.ini 为准，不再反复导入旧配置。
        try
        {
            _store.Save(configs);
            AppendStatus($"首次使用：已生成并保存 IO.ini（{configs.Count} 个功能，" +
                         $"{(IoConfigStore.FindLegacySettingIni() is null ? "未找到旧 Setting.INI" : "含旧 Setting.INI 导入")}）；后续以 IO.ini 为准");
        }
        catch (Exception ex)
        {
            AppendStatus($"首次生成 IO.ini 失败（{ex.GetType().Name}），本次仅在内存中使用：{ex.Message}");
        }
    }

    public void StopPolling()
    {
        _pollingStopped = true;
        _poll.Stop();
    }

    private void AppendStatus(string message)
        => StatusText = $"{DateTime.Now:HH:mm:ss}  {message}";

    private void Add()
    {
        var index = 1;
        while (Rows.Any(r => string.Equals(r.Key, $"自定义{index}", StringComparison.Ordinal)))
            index++;

        var (card, bit) = FindFreeOutputSlot();
        var row = new IoConfigRow(new IoFunctionConfig
        {
            Key = $"自定义{index}",
            Name = $"新功能{index}",
            Direction = IoDirection.Output,
            Card = card,
            Bit = bit,
            Note = "现场配置"
        }, _io, AppendStatus);

        Rows.Add(row);
        SelectedRow = row;
        AppendStatus($"已新增 {row.Name}（卡{card}/位{bit}），改好后点「测试」验证，再保存");
    }

    private void Delete()
    {
        if (SelectedRow is null)
            return;

        var index = Rows.IndexOf(SelectedRow);
        var name = SelectedRow.Name;
        Rows.Remove(SelectedRow);
        SelectedRow = Rows.Count > 0 ? Rows[Math.Min(index, Rows.Count - 1)] : null;
        AppendStatus($"已删除 {name}（保存后生效）");
    }

    private void Save()
    {
        var configs = Rows.Select(r => r.ToConfig()).ToList();
        var (error, warning) = Validate(configs);
        if (error.Length > 0)
        {
            AppendStatus(error);
            return;
        }

        try
        {
            _store.Save(configs);
            AppendStatus($"已保存 {configs.Count} 个 IO 功能到 {ConfigPath}" +
                         (warning.Length > 0 ? $"；注意：{warning}" : ""));
        }
        catch (Exception ex)
        {
            AppendStatus($"保存失败：{ex.GetType().Name} - {ex.Message}");
        }
    }

    private void ImportLegacy()
    {
        var configs = Rows.Select(r => r.ToConfig()).ToList();
        var unconfiguredBefore = configs.Count(c => !c.IsConfigured);

        if (!IoConfigStore.TryApplyLegacy(configs, onlyUnconfigured: true))
        {
            AppendStatus("未找到旧 Setting.INI（程序目录 Configuration 或旧工程目录）");
            return;
        }

        Rows.Clear();
        foreach (var config in configs)
            Rows.Add(new IoConfigRow(config, _io, AppendStatus));

        SelectedRow = Rows.FirstOrDefault();

        var unconfiguredAfter = configs.Count(c => !c.IsConfigured);
        AppendStatus(unconfiguredBefore == unconfiguredAfter
            ? "没有可导入的未配置行；IO.ini 里已配置的卡号/位号保持不变"
            : $"已从旧 Setting.INI 填充 {unconfiguredBefore - unconfiguredAfter} 个未配置功能（已配置的行未改动），请逐点测试后保存");
    }

    /// <summary>按卡读取输入/输出掩码，批量刷新每行状态；未配置的行显示“未配置”。</summary>
    public async Task RefreshStatesAsync(bool updateStatus)
    {
        if (_pollingStopped || Interlocked.Exchange(ref _refreshBusy, 1) != 0)
            return;

        try
        {
            var rows = Rows.ToArray();
            foreach (var row in rows.Where(r => !r.IsConfigured))
                row.MarkUnconfigured();

            if (!_io.IsReady)
            {
                if (updateStatus)
                    AppendStatus("运动控制卡未就绪（模拟模式），无法读取 IO");
                return;
            }

            var groups = rows.Where(r => r.IsConfigured)
                             .GroupBy(r => (r.IsOutput, r.Card))
                             .ToList();

            var okCount = 0;
            foreach (var group in groups)
            {
                var (isOutput, card) = group.Key;
                if (isOutput)
                {
                    var (ok, mask) = await _io.ReadOutputsAsync(card);
                    if (_pollingStopped)
                        return;
                    if (!ok)
                        continue;

                    okCount++;
                    foreach (var row in group)
                    {
                        var conducting = (mask & (1 << (row.Bit - 1))) != 0; // 1 = 导通/低电平
                        var logicalOn = row.LevelText == "低" ? conducting : !conducting;
                        row.ApplyOutputState(logicalOn);
                    }
                }
                else
                {
                    var (ok, mask) = await _io.ReadInputsAsync(card);
                    if (_pollingStopped)
                        return;
                    if (!ok)
                        continue;

                    okCount++;
                    foreach (var row in group)
                    {
                        var rawHigh = (mask & (1 << (row.Bit - 1))) != 0 ? 1 : 0;
                        row.ApplyInputRaw(rawHigh);
                    }
                }
            }

            if (updateStatus)
                AppendStatus(okCount > 0 ? $"已刷新 IO 状态（{DateTime.Now:HH:mm:ss}）" : "读取 IO 状态失败");
        }
        catch (Exception ex)
        {
            if (updateStatus && !_pollingStopped)
                AppendStatus($"读取 IO 状态异常：{ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshBusy, 0);
        }
    }

    private static (string Error, string Warning) Validate(IReadOnlyList<IoFunctionConfig> configs)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used = new Dictionary<(bool IsOutput, int Card, int Bit), string>();

        foreach (var cfg in configs)
        {
            if (string.IsNullOrWhiteSpace(cfg.Name))
                errors.Add($"功能 [{cfg.Key}] 名称为空");

            if (!keys.Add(cfg.Key))
                errors.Add($"功能 Key 重复：{cfg.Key}");

            var cardEmpty = cfg.Card == 0;
            var bitEmpty = cfg.Bit == 0;
            if (cardEmpty != bitEmpty)
                errors.Add($"功能「{cfg.Name}」卡号/位号要一起填（或都留空）");

            if (!cardEmpty && !bitEmpty && !cfg.IsConfigured)
                errors.Add($"功能「{cfg.Name}」卡号/位号超出范围（卡 1~{IoDefaults.MaxCard}，位 1~{IoDefaults.PointsPerCard}）");

            if (cfg.IsConfigured)
            {
                var key = (cfg.IsOutput, cfg.Card, cfg.Bit);
                if (used.TryGetValue(key, out var other))
                    warnings.Add($"「{other}」与「{cfg.Name}」映射到同一个{cfg.DirectionText}点（卡{cfg.Card}/位{cfg.Bit}），如为别名可忽略");
                else
                    used[key] = cfg.Name;
            }
        }

        return (errors.Count == 0 ? "" : "未保存：" + string.Join("；", errors.Take(3)),
                warnings.Count == 0 ? "" : string.Join("；", warnings.Take(3)));
    }

    private (int Card, int Bit) FindFreeOutputSlot()
    {
        var used = Rows.Where(r => r.IsOutput && r.IsConfigured)
                       .Select(r => (r.Card, r.Bit))
                       .ToHashSet();

        for (var card = 1; card <= IoDefaults.MaxCard; card++)
        for (var bit = 1; bit <= IoDefaults.PointsPerCard; bit++)
        {
            if (!used.Contains((card, bit)))
                return (card, bit);
        }

        return (0, 0);
    }
}
