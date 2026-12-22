using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using AwgWpf.Io;
using AwgWpf.Sensor;

namespace AwgWpf.ViewModels;

/// <summary>传感器设置表格的一行。</summary>
public sealed class SensorRow : ObservableObject
{
    private readonly SensorConfig _sensor;
    private string _readingText = "—";
    private string _voltageText = "—";
    private string _stateText = "";

    public SensorRow(SensorConfig sensor) => _sensor = sensor;

    public SensorConfig Model => _sensor;

    public IReadOnlyList<string> KindOptions { get; } = SensorKinds.All;

    public IReadOnlyList<string> InterfaceOptions { get; } = new[] { "模拟量输入", "IO 输入", "虚拟" };

    public IReadOnlyList<string> CardOptions { get; } = new[] { "1", "2", "3", "4" };

    public IReadOnlyList<string> DecimalsOptions { get; } = new[] { "0", "1", "2", "3", "4", "5", "6" };

    /// <summary>IO 功能表里的输入点（接口=IO 输入时用）。</summary>
    public IReadOnlyList<string> IoInputOptions
        => IoHub.Store.Load()
            .Where(f => f.Direction == IoDirection.Input)
            .Select(f => f.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public string Name
    {
        get => _sensor.Name;
        set
        {
            if (_sensor.Name == value)
                return;

            _sensor.Name = value ?? "";
            OnPropertyChanged();
        }
    }

    public string KindText
    {
        get => _sensor.Kind;
        set
        {
            var text = value ?? "";
            if (_sensor.Kind == text)
                return;

            var previousDefaultUnit = SensorKinds.DefaultUnit(_sensor.Kind);

            // 类型变了、单位还是上一种类型的默认值（或空）时，自动带上新类型的默认单位
            if (string.IsNullOrWhiteSpace(_sensor.Unit)
                || string.Equals(_sensor.Unit, previousDefaultUnit, StringComparison.OrdinalIgnoreCase))
            {
                var unit = SensorKinds.DefaultUnit(text);
                if (!string.Equals(_sensor.Unit, unit, StringComparison.Ordinal))
                {
                    _sensor.Unit = unit;
                    OnPropertyChanged(nameof(Unit));
                }
            }

            _sensor.Kind = text;
            OnPropertyChanged();
        }
    }

    public string InterfaceText
    {
        get => _sensor.InterfaceText;
        set
        {
            var kind = value switch
            {
                "IO 输入" => SensorInterface.DigitalInput,
                "虚拟" => SensorInterface.Virtual,
                _ => SensorInterface.Analog
            };
            if (_sensor.Interface == kind)
                return;

            _sensor.Interface = kind;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAnalog));
            OnPropertyChanged(nameof(IsDigital));
            OnPropertyChanged(nameof(IsVirtual));
        }
    }

    /// 是否Analog。
    public bool IsAnalog => _sensor.Interface == SensorInterface.Analog;

    /// 是否Digital。
    public bool IsDigital => _sensor.Interface == SensorInterface.DigitalInput;

    /// 是否Virtual。
    public bool IsVirtual => _sensor.Interface == SensorInterface.Virtual;

    public string CardText
    {
        get => _sensor.Card.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (!int.TryParse(value, out var card) || _sensor.Card == card)
            {
                OnPropertyChanged();
                return;
            }

            _sensor.Card = card;
            OnPropertyChanged();
        }
    }

    public string ChannelText
    {
        get => _sensor.Channel.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (!int.TryParse(value, out var channel) || _sensor.Channel == channel)
            {
                OnPropertyChanged();
                return;
            }

            _sensor.Channel = channel;
            OnPropertyChanged();
        }
    }

    public string VoltMinText
    {
        get => Format(_sensor.VoltMin);
        set => SetNumber(value, v => _sensor.VoltMin = v, nameof(VoltMinText));
    }

    public string VoltMaxText
    {
        get => Format(_sensor.VoltMax);
        set => SetNumber(value, v => _sensor.VoltMax = v, nameof(VoltMaxText));
    }

    public string ValueMinText
    {
        get => Format(_sensor.ValueMin);
        set => SetNumber(value, v => _sensor.ValueMin = v, nameof(ValueMinText));
    }

    public string ValueMaxText
    {
        get => Format(_sensor.ValueMax);
        set => SetNumber(value, v => _sensor.ValueMax = v, nameof(ValueMaxText));
    }

    public string ZeroText
    {
        get => Format(_sensor.ZeroOffset);
        set => SetNumber(value, v => _sensor.ZeroOffset = v, nameof(ZeroText));
    }

    public string Unit
    {
        get => _sensor.Unit;
        set
        {
            if (_sensor.Unit == value)
                return;

            _sensor.Unit = value ?? "";
            OnPropertyChanged();
        }
    }

    public string DecimalsText
    {
        get => _sensor.Decimals.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (!int.TryParse(value, out var decimals) || _sensor.Decimals == decimals)
            {
                OnPropertyChanged();
                return;
            }

            _sensor.Decimals = decimals;
            OnPropertyChanged();
        }
    }

    public string DigitalFunction
    {
        get => _sensor.DigitalFunction;
        set
        {
            if (_sensor.DigitalFunction == value)
                return;

            _sensor.DigitalFunction = value ?? "";
            OnPropertyChanged();
        }
    }

    public bool Enabled
    {
        get => _sensor.Enabled;
        set
        {
            if (_sensor.Enabled == value)
                return;

            _sensor.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string Note
    {
        get => _sensor.Note;
        set
        {
            if (_sensor.Note == value)
                return;

            _sensor.Note = value ?? "";
            OnPropertyChanged();
        }
    }

    /// <summary>最近一次读数（工程值 + 单位）。</summary>
    public string ReadingText
    {
        get => _readingText;
        private set => SetProperty(ref _readingText, value);
    }

    /// <summary>最近一次原始电压（调试用）。</summary>
    public string VoltageText
    {
        get => _voltageText;
        private set => SetProperty(ref _voltageText, value);
    }

    /// <summary>读数状态 / 失败原因。</summary>
    public string StateText
    {
        get => _stateText;
        private set => SetProperty(ref _stateText, value);
    }

    public async Task ReadAsync(CancellationToken ct = default)
    {
        if (!_sensor.Enabled)
        {
            ReadingText = "—";
            VoltageText = "—";
            StateText = "已停用";
            return;
        }

        var reading = await SensorService.ReadAsync(_sensor, ct);
        Apply(reading);
    }

    /// 应用设置。
    public void Apply(SensorReading reading)
    {
        if (!reading.Ok)
        {
            ReadingText = "—";
            VoltageText = "—";
            StateText = reading.Error;
            return;
        }

        ReadingText = reading.Text;
        VoltageText = double.IsNaN(reading.Voltage)
            ? $"电平 {reading.Raw}"
            : $"{reading.Voltage:0.###} V";
        StateText = $"OK（原始 {reading.Raw}）";
    }

    public bool TryToSensor(out SensorConfig sensor, out string error)
    {
        sensor = _sensor;
        error = "";

        _sensor.Name = (_sensor.Name ?? "").Trim();
        if (_sensor.Name.Length == 0)
        {
            error = "名称不能为空";
            return false;
        }

        if (_sensor.Interface == SensorInterface.Analog)
        {
            if (_sensor.Card is < 1 or > SensorService.MaxCard)
            {
                error = $"「{_sensor.Name}」卡号需为 1~{SensorService.MaxCard}";
                return false;
            }

            if (_sensor.Channel is < 1 or > SensorService.MaxChannel)
            {
                error = $"「{_sensor.Name}」通道需为 1~{SensorService.MaxChannel}";
                return false;
            }

            if (Math.Abs(_sensor.VoltMax - _sensor.VoltMin) < 1e-9)
            {
                error = $"「{_sensor.Name}」电压上下限不能相同（无法换算）";
                return false;
            }
        }

        if (_sensor.Interface == SensorInterface.DigitalInput && string.IsNullOrWhiteSpace(_sensor.DigitalFunction))
        {
            error = $"「{_sensor.Name}」接口是 IO 输入，但没选 IO 输入功能";
            return false;
        }

        _sensor.Decimals = Math.Clamp(_sensor.Decimals, 0, 6);
        return true;
    }

    private void SetNumber(string? text, Action<double> apply, string propertyName)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            apply(value);
        }

        OnPropertyChanged(propertyName);
    }

    private static string Format(double value)
        => value.ToString("0.######", CultureInfo.CurrentCulture);
}

/// <summary>传感器设置窗口的 ViewModel：表格 + 定时读数 + 刷新频率。</summary>
public sealed class SensorSettingsViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private bool _reading;
    private string _statusText = "";
    private bool _autoRead;
    private int _refreshIntervalMs = SensorHub.RefreshIntervalMs;

    public SensorSettingsViewModel()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(_refreshIntervalMs) };
        _timer.Tick += async (_, _) => await ReadAllAsync();

        Load();
    }

    public ObservableCollection<SensorRow> Rows { get; } = new();

    public string ConfigPath => SensorHub.ConfigPath;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>刷新间隔候选值（ms），下拉只是建议，也可以直接输入其它值。</summary>
    public IReadOnlyList<string> RefreshIntervalOptions { get; } =
        new[] { "100", "200", "250", "500", "1000", "2000", "3000", "5000" };

    /// <summary>自动读数刷新间隔（ms），改完立即生效，「保存」后写入 Sensors.ini。</summary>
    public string RefreshIntervalText
    {
        get => _refreshIntervalMs.ToString(CultureInfo.CurrentCulture);
        set
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var interval)
                && !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out interval))
            {
                OnPropertyChanged();
                return;
            }

            var clamped = SensorConfig.ClampRefreshInterval(interval);
            if (_refreshIntervalMs == clamped)
            {
                OnPropertyChanged();
                return;
            }

            _refreshIntervalMs = clamped;
            _timer.Interval = TimeSpan.FromMilliseconds(clamped);
            OnPropertyChanged();
            OnPropertyChanged(nameof(RefreshSummary));
            StatusText = $"刷新间隔已改为 {clamped} ms（{1000.0 / clamped:0.0} Hz），点「保存」后写入配置";
        }
    }

    public int RefreshIntervalMs => _refreshIntervalMs;

    /// <summary>“500 ms（2.0 Hz）”这样的提示。</summary>
    public string RefreshSummary => $"{_refreshIntervalMs} ms（{1000.0 / Math.Max(1, _refreshIntervalMs):0.0} Hz）";

    /// <summary>自动读数（按刷新间隔，默认 500ms）。</summary>
    public bool AutoRead
    {
        get => _autoRead;
        set
        {
            if (!SetProperty(ref _autoRead, value))
                return;

            if (value)
            {
                _timer.Start();
                _ = ReadAllAsync();
            }
            else
            {
                _timer.Stop();
            }
        }
    }

    /// 加载数据。
    public void Load()
    {
        Rows.Clear();
        _refreshIntervalMs = SensorHub.RefreshIntervalMs;
        _timer.Interval = TimeSpan.FromMilliseconds(_refreshIntervalMs);
        OnPropertyChanged(nameof(RefreshIntervalText));
        OnPropertyChanged(nameof(RefreshSummary));

        foreach (var sensor in SensorHub.Sensors)
            Rows.Add(new SensorRow(sensor.Clone()));

        if (Rows.Count == 0)
        {
            // 首次使用给两条示例，方便照着改；不点保存不会写文件
            Rows.Add(new SensorRow(SensorConfig.CreateDefault(1)));
            Rows.Add(new SensorRow(new SensorConfig
            {
                Key = "Sensor2",
                Name = "传感器2",
                Kind = SensorKinds.Distance,
                Unit = SensorKinds.DefaultUnit(SensorKinds.Distance),
                Card = 1,
                Channel = 2,
                VoltMin = 0,
                VoltMax = 10,
                ValueMin = 0,
                ValueMax = 1000,
                Decimals = 3
            }));
            StatusText = "还没有传感器配置：已放了两条示例，改好后点「保存」";
        }
        else
        {
            StatusText = $"共 {Rows.Count} 个传感器（{SensorHub.ConfigPath}）";
        }
    }

    public SensorRow AddRow()
    {
        var index = Rows.Count + 1;
        while (Rows.Any(r => string.Equals(r.Name, $"传感器{index}", StringComparison.OrdinalIgnoreCase)))
            index++;

        var sensor = SensorConfig.CreateDefault(index);
        sensor.Key = $"Sensor{index}";
        sensor.Channel = Math.Min(index, SensorService.MaxChannel);

        var row = new SensorRow(sensor);
        Rows.Add(row);
        StatusText = $"已新增「{row.Name}」，请选择卡号/通道和量程后保存";
        return row;
    }

    public void DeleteRow(SensorRow? row)
    {
        if (row is null)
            return;

        Rows.Remove(row);
        StatusText = "已删除一行，点「保存」后生效";
    }

    /// 保存数据/结果。
    public bool Save()
    {
        var sensors = new List<SensorConfig>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in Rows)
        {
            if (!row.TryToSensor(out var sensor, out var error))
            {
                StatusText = error;
                return false;
            }

            if (!names.Add(sensor.Name))
            {
                StatusText = $"名称重复：「{sensor.Name}」（流程按名称/键引用传感器）";
                return false;
            }

            sensors.Add(sensor.Clone());
        }

        for (var i = 0; i < sensors.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(sensors[i].Key))
                sensors[i].Key = $"Sensor{i + 1}";
        }

        SensorHub.Update(sensors, _refreshIntervalMs);
        StatusText = $"已保存 {sensors.Count} 个传感器、刷新间隔 {_refreshIntervalMs} ms 到 {SensorHub.ConfigPath}";
        return true;
    }

    /// <summary>读一遍所有启用的传感器（窗口关闭后定时器会停）。</summary>
    public async Task ReadAllAsync()
    {
        if (_reading)
            return;

        try
        {
            _reading = true;
            foreach (var row in Rows.ToArray())
                await row.ReadAsync();
        }
        finally
        {
            _reading = false;
        }
    }

    /// 停止采集/流程。
    public void Stop()
    {
        _timer.Stop();
        _autoRead = false;
    }
}
