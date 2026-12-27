using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Thorlabs.TLBP2.Interop;

namespace AwgWpf.Beam;

/// <summary>BP209 操作失败（已翻译成现场可读的中文原因）。</summary>
public sealed class BeamProfilerException : Exception
{
    public BeamProfilerException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// 索雷博 BP209 扫描缝光束分析仪服务。
/// 所有驱动调用都排到同一条 STA 工作线程上串行执行，避免 VISA/驱动不接受跨线程调用；
/// 上层（初始化窗口、主界面）只通过异步方法访问，不会阻塞 UI。
/// </summary>
public sealed class BeamProfilerService : IDisposable
{
    /// <summary>官方 Beam 截图中的限幅水平 13.52%（标称 13.5%，即 1/e²）。</summary>
    private const float OfficialClipLevel = 0.1352f;

    /// <summary>官方“整个感兴趣区 / 全 ROI”的计算区域：驱动接口范围就是 0~9000 µm。</summary>
    private const float OfficialCalculationLeft = 0f;
    private const float OfficialCalculationRight = 9000f;

    /// <summary>官方参考点“探测器中心”在原始 0~9000 µm 坐标中的位置。</summary>
    private const double OfficialReferencePositionMicrons = 4500.0;

    /// <summary>官方默认允许的扫描速度偏差；超过后 Beam 会提示“扫描速度不稳定”。</summary>
    private const double OfficialSpeedToleranceRps = 0.1;

    /// <summary>
    /// 仅用于 2D/3D 显示的滚动平均帧数。原工程测量时是 5 帧平均；
    /// 这里取 3 帧，在稳住弱光噪声的同时尽量缩短“关光后光斑拖影”的时间。
    /// 计算表仍使用驱动当前帧结果，不改变峰值/宽度数值。
    /// </summary>
    private const int DisplayAverageFrames = 3;

    private readonly Func<BeamProfilerSettings> _settingsProvider;
    private readonly BlockingCollection<Action> _queue = new();
    private readonly object _workerGate = new();
    private readonly Dictionary<int, List<BeamSlitProfile>> _displayHistory = new();
    private readonly Dictionary<int, double> _displayOffsets = new();

    private Thread? _worker;
    private TLBP2? _device;
    private BeamDeviceInfo? _info;
    private float _clipLevel = OfficialClipLevel;
    private int _noDataStreak;
    private bool _hasProfilesEver;
    private bool _loggedRawArrays;
    private DateTime _lastProfilesAt;
    private volatile bool _connected;
    private volatile bool _disposing;
    private volatile bool _disposed;

    /// 构造服务：settingsProvider 提供最新采集设置。
    public BeamProfilerService(Func<BeamProfilerSettings> settingsProvider)
    {
        _settingsProvider = settingsProvider;
    }

    /// 是否已连接 BP209。
    public bool IsConnected => _connected;

    /// 已连接设备的信息；未连接为 null。
    public BeamDeviceInfo? DeviceInfo => _info;

    /// <summary>连接/断开时在工作线程触发；界面层自行切回 UI 线程。</summary>
    public event EventHandler? ConnectionChanged;

    /// <summary>枚举当前连到本机的 BP209（VISA 资源字符串）。</summary>
    public Task<IReadOnlyList<string>> EnumerateAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(EnumerateCore, cancellationToken);

    /// <summary>连接指定资源的 BP209，并应用当前采集设置。</summary>
    public Task<BeamDeviceInfo> ConnectAsync(string resource, CancellationToken cancellationToken = default)
        => InvokeAsync(() => ConnectCore(resource), cancellationToken);

    /// 异步断开设备。
    public Task DisconnectAsync() => InvokeAsync(() => { DisconnectCore(); return true; });

    /// <summary>读取一帧；没有新扫描时返回 null。</summary>
    public Task<BeamFrame?> AcquireAsync(CancellationToken cancellationToken = default)
        => InvokeAsync(AcquireCore, cancellationToken);

    /// <summary>把新设置下发到已连接的设备。</summary>
    public Task ApplySettingsAsync(BeamProfilerSettings settings)
        => InvokeAsync(() => { ApplyCore(settings); return true; });

    /// 释放设备资源。
    public void Dispose()
    {
        Thread? worker;
        TaskCompletionSource<bool>? done = null;
        lock (_workerGate)
        {
            if (_disposed || _disposing)
                return;

            // 先封住入口，再排断开命令；保证断开之后队列里不会再出现新驱动调用。
            _disposing = true;
            worker = _worker;
            if (worker is not null)
            {
                var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                done = completion;
                try
                {
                    _queue.Add(() =>
                    {
                        try
                        {
                            DisconnectCore();
                        }
                        finally
                        {
                            completion.TrySetResult(true);
                        }
                    });
                }
                catch (InvalidOperationException)
                {
                    completion.TrySetResult(true);
                }
            }
        }

        if (done is not null && !done.Task.Wait(TimeSpan.FromSeconds(5)))
            BeamProfilerLog.Write("BP209 释放超时：工作线程未能在 5 秒内完成断开；不再接受新设备命令。");

        lock (_workerGate)
        {
            _disposed = true;
            _queue.CompleteAdding();
        }

        if (worker is not null && !worker.Join(TimeSpan.FromSeconds(2)))
        {
            BeamProfilerLog.Write("BP209 释放超时：STA 工作线程在关闭队列后仍未退出。");
        }
    }

    // ---------------- 工作线程 ----------------

    private Task<T> InvokeAsync<T>(Func<T> body, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<T>(cancellationToken);

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_workerGate)
        {
            if (_disposing || _disposed)
                return Task.FromException<T>(new ObjectDisposedException(nameof(BeamProfilerService)));

            EnsureWorker();
            try
            {
                _queue.Add(() =>
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        tcs.TrySetCanceled(cancellationToken);
                        return;
                    }

                    try
                    {
                        tcs.TrySetResult(body());
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                tcs.TrySetException(new ObjectDisposedException(nameof(BeamProfilerService)));
            }
        }

        return tcs.Task;
    }

    private void EnsureWorker()
    {
        if (_worker is not null)
            return;

        lock (_workerGate)
        {
            if (_worker is not null)
                return;

            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "BP209"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _worker = thread;
        }
    }

    private void WorkerLoop()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch
            {
                // 工作项内部应把异常写入 TaskCompletionSource；这里只兜底，避免线程退出
            }
        }
    }

    // ---------------- 驱动操作（全部在工作线程执行） ----------------

    private IReadOnlyList<string> EnumerateCore()
    {
        TLBP2? probe = null;
        try
        {
            probe = new TLBP2(IntPtr.Zero);
            var rc = probe.get_connected_devices(null, out var deviceCount);
            if (rc != 0 || deviceCount == 0)
                return Array.Empty<string>();

            var devices = new bp2_device[deviceCount];
            rc = probe.get_connected_devices(devices, out deviceCount);
            if (rc != 0)
                return Array.Empty<string>();

            return devices
                .Take((int)Math.Min(deviceCount, (uint)devices.Length))
                .Select(d => d.ResourceString?.Trim() ?? "")
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (ExternalException ex) when (IsResourceNotFound(ex))
        {
            return Array.Empty<string>();
        }
        catch (Exception ex)
        {
            throw new BeamProfilerException(Translate(ex), ex);
        }
        finally
        {
            try
            {
                probe?.Dispose();
            }
            catch
            {
                // ignore
            }
        }
    }

    private BeamDeviceInfo ConnectCore(string resource)
    {
        if (string.IsNullOrWhiteSpace(resource))
            throw new BeamProfilerException("没有选择 BP209 设备。");

        DisconnectCore();

        var settings = _settingsProvider().Clone();
        settings.Normalize();

        TLBP2? device = null;
        try
        {
            device = new TLBP2(resource.Trim(), false, false)
                     ?? throw new BeamProfilerException("创建 BP209 会话失败（返回空对象）。");

            var (sampleCount, resolution) = Configure(device, settings);
            var info = ReadInfo(device, resource.Trim(), settings, sampleCount, resolution);

            _device = device;
            _info = info;
            _connected = true;
            _noDataStreak = 0;
            _hasProfilesEver = false;
            _loggedRawArrays = false;
            _lastProfilesAt = default;
            _displayHistory.Clear();
            _displayOffsets.Clear();
            BeamProfilerLog.Write($"已连接 {info.DisplayName}，资源={info.ResourceString}，" +
                                  $"驱动={info.DriverVersion}，扫描速度={info.DrumSpeedRps:0.##} rps，" +
                                  $"波长={info.WavelengthNm:0.##} nm，采样={info.SampleCount}，分辨率={info.SampleResolutionMicrons:0.###} µm");
            BeamProfilerLog.Write($"采集设置：狭缝={_settingsProvider().SlitWidthMicrons}µm，" +
                                  $"平均={_settingsProvider().AverageCount}/{_settingsProvider().AverageMode}，" +
                                  $"自动增益={_settingsProvider().AutoGain}，ROI={_settingsProvider().UseRoi}，" +
                                  "参考=探测器中心(4500µm)，限幅=13.52%，带宽=125kHz，光束宽度校正=是，max hold=否，" +
                                  "计算区域=全 ROI 0~9000µm");

            try
            {
                var gains = new byte[4];
                if (device.get_gains(gains, out var powerGain) == 0)
                    BeamProfilerLog.Write(
                        $"增益：狭缝={string.Join("/", gains)}，功率窗口={powerGain}，自动增益={_settingsProvider().AutoGain}");
            }
            catch
            {
                // 可选诊断
            }

            try
            {
                var refs = new List<string>(4);
                for (var i = 0; i < 4; i++)
                {
                    if (device.get_reference_position((byte)i, out var preset, out var position) == 0)
                        refs.Add($"#{i + 1} preset={preset}, pos={position:0.###}");
                }

                if (refs.Count > 0)
                    BeamProfilerLog.Write("位置参考：" + string.Join("；", refs));
            }
            catch
            {
                // 可选诊断
            }
            RaiseConnectionChanged();
            return info;
        }
        catch (Exception ex)
        {
            try
            {
                device?.Dispose();
            }
            catch
            {
                // ignore
            }

            _device = null;
            _info = null;
            _connected = false;
            BeamProfilerLog.Write($"连接 {resource} 失败：{ex.GetType().Name} - {ex.Message}");
            throw ex as BeamProfilerException ?? new BeamProfilerException(Translate(ex), ex);
        }
    }

    private (ushort SampleCount, double ResolutionMicrons) Configure(TLBP2 device, BeamProfilerSettings settings)
    {
        // ROI 会改变孔径/采样点数：必须先 set_use_roi，再 set_drum_speed_ex。
        // 反过来会在切回全孔径后仍保留 0.9 mm/1452 点，光斑移出小窗口后只剩噪声、跳动。
        TryIgnore(() => device.set_use_roi(settings.UseRoi));

        var speed = Math.Clamp(settings.DrumSpeedRps, 2.0, 20.0);
        var rc = device.set_drum_speed_ex(speed, out var sampleCount, out var resolution);
        if (rc < 0)
            throw new BeamProfilerException($"设置 BP209 扫描速度失败（返回 {rc}）。");

        TryIgnore(() => device.set_auto_gain(settings.AutoGain));
        TryIgnore(() => device.set_averaging((byte)Math.Clamp(settings.AverageCount, 1, 100),
            (byte)(settings.AverageMode == 1 ? 1 : 0)));

        if (settings.WavelengthNm > 0)
            TryIgnore(() => device.set_wavelength(settings.WavelengthNm));

        // 计算区域/参考位置最后再下发一次，避免前面的 ROI/平均设置把它们改回默认。
        ApplyOfficialCalculationSettings(device);
        LogActualSettings(device, "连接");
        return (sampleCount, resolution);
    }

    /// <summary>
    /// 把与 Thorlabs Beam 计算相关的参数统一到官方截图/说明书的状态。
    /// 连接后和每次“开始”都调用一次，避免开始采集时只下发速度而丢失限幅、全 ROI、
    /// 参考位置和光束宽度校正，导致同一位置的计算结果与官方不一致。
    /// </summary>
    private static void ApplyOfficialCalculationSettings(TLBP2 device)
    {
        // 官方默认：位置校正/扫描速率校正开启，max hold 关闭，限幅 13.52%
        TryIgnore(() => device.set_position_correction(true));
        TryIgnore(() => device.set_speed_correction(true));
        TryIgnore(() => device.set_max_hold(false));
        TryIgnore(() => device.set_clip_level(OfficialClipLevel));

        // 官方截图：X/Y 带宽都是 125 kHz
        TryIgnore(() => device.set_bandwidths(new[] { 125.0, 125.0, 125.0, 125.0 }));

        for (var i = 0; i < 4; i++)
        {
            var index = i;
            // 官方“校正光束宽度”默认勾选
            TryIgnore(() => device.set_beam_width_correction((byte)index, true));
            // 官方“计算区域=整个感兴趣区（全 ROI）”。驱动文档规定 border 范围 0~9000 µm，
            // 不是显示坐标的 -4500~+4500，所以这里必须是 0~9000。
            TryIgnore(() => device.set_calculation_area(
                (byte)index, false, OfficialClipLevel, OfficialCalculationLeft, OfficialCalculationRight));
            // 官方截图 16/18 的“参考点=探测器中心”，X/Y 都显示 4500.00 µm。
            // 必须在 set_use_roi / set_calculation_area 之后设置：现场日志显示开 ROI 时
            // 计算区域会把参考点改回 preset0/9000，导致 X 峰值整体偏移约 4500。
            TryIgnore(() => device.set_reference_position(
                (byte)index, 4, OfficialReferencePositionMicrons));
        }
    }

    private BeamDeviceInfo ReadInfo(
        TLBP2 device, string resource, BeamProfilerSettings settings, ushort sampleCount, double resolution)
    {
        var instrumentName = ReadText(device.get_instrument_name);
        var serial = ReadText(device.get_serial_number);
        var revision = "";
        try
        {
            var revisionText = new StringBuilder(256);
            var revisionNumber = new StringBuilder(256);
            if (device.revision_query(revisionText, revisionNumber) == 0)
                revision = revisionText.ToString().Trim();
        }
        catch
        {
            // 可选信息
        }

        var cpld = ReadText(device.get_cpld_version);

        var wavelength = ReadDouble(device.get_wavelength, 0);
        var wavelengthMin = 0.0;
        var wavelengthMax = 0.0;
        TryIgnore(() =>
        {
            device.get_wavelength_range(out var min, out var max);
            wavelengthMin = min;
            wavelengthMax = max;
        });

        // 这里保存“目标扫描速率”，实际转速在每帧里单独读取并显示；
        // 不能把 get_drum_speed 的瞬时值当成目标值，否则 10.17 会被误认为目标，
        // 反而看不出官方提示的“实际 ≠ 目标”。
        var drumSpeed = settings.DrumSpeedRps;
        if (!double.IsFinite(drumSpeed) || drumSpeed <= 0)
            drumSpeed = 10.0;

        var speedMin = 2.0;
        var speedMax = 20.0;
        TryIgnore(() =>
        {
            device.get_drum_speed_range(out var min, out var max);
            speedMin = min;
            speedMax = max;
        });

        TryIgnore(() => device.get_clip_level(out _clipLevel));

        var slits = ReadSlits(device);
        return new BeamDeviceInfo(
            resource,
            string.IsNullOrWhiteSpace(instrumentName) ? "Thorlabs BP209" : instrumentName,
            serial,
            string.IsNullOrWhiteSpace(revision) ? "" : revision,
            cpld,
            wavelength,
            wavelengthMin,
            wavelengthMax,
            drumSpeed,
            speedMin,
            speedMax,
            sampleCount,
            resolution,
            slits);
    }

    private static IReadOnlyList<BeamSlitInfo> ReadSlits(TLBP2 device)
    {
        try
        {
            var used = new byte[4];
            var length = new byte[4];
            var width = new byte[4];
            var orientation = new byte[4];
            var rc = device.get_slit_parameter(used, length, width, orientation);
            if (rc == 0)
            {
                var list = new List<BeamSlitInfo>(4);
                for (var i = 0; i < 4; i++)
                {
                    list.Add(new BeamSlitInfo(i, used[i] != 0, length[i], width[i], orientation[i]));
                }

                if (list.Any(s => s.Used && s.WidthMicrons > 0))
                    return list;
            }
        }
        catch
        {
            // 某些固件不支持查询时使用默认布局
        }

        return new[]
        {
            new BeamSlitInfo(0, true, 9, 25, 0),
            new BeamSlitInfo(1, true, 9, 25, 1),
            new BeamSlitInfo(2, true, 9, 5, 0),
            new BeamSlitInfo(3, true, 9, 5, 1)
        };
    }

    private void ApplyCore(BeamProfilerSettings settings)
    {
        var device = _device;
        if (device is null)
            return;

        settings = settings.Clone();
        settings.Normalize();

        _noDataStreak = 0;
        _displayHistory.Clear();
        _displayOffsets.Clear();

        // 必须先切 ROI，再下发扫描速度：ROI 开/关决定孔径和采样点数，
        // 反序会让“关闭 ROI”后仍保留 1452 点/0.9 mm，光斑移出小窗口就只剩噪声。
        TryIgnore(() => device.set_use_roi(settings.UseRoi));

        var speed = Math.Clamp(settings.DrumSpeedRps, 2.0, 20.0);
        var rc = device.set_drum_speed_ex(speed, out var sampleCount, out var resolution);
        if (rc < 0)
            throw new BeamProfilerException($"设置 BP209 扫描速度失败（返回 {rc}）。");

        // 每次开始都重新下发完整官方参数：只改速度会让限幅/全 ROI/参考位置保持旧值，
        // 这是“同一位置官方与软件数值不同”的一个隐蔽来源。
        TryIgnore(() => device.set_auto_gain(settings.AutoGain));
        TryIgnore(() => device.set_averaging((byte)Math.Clamp(settings.AverageCount, 1, 100),
            (byte)(settings.AverageMode == 1 ? 1 : 0)));

        var actualWavelength = _info?.WavelengthNm ?? 0;
        if (settings.WavelengthNm > 0)
        {
            TryIgnore(() => device.set_wavelength(settings.WavelengthNm));
            actualWavelength = ReadDouble(device.get_wavelength, actualWavelength);
        }

        // 计算区域/参考位置最后下发，确保不被 ROI/平均/波长设置覆盖。
        ApplyOfficialCalculationSettings(device);

        if (_info is not null)
        {
            _info = _info with
            {
                DrumSpeedRps = speed,
                SampleCount = sampleCount,
                SampleResolutionMicrons = resolution,
                WavelengthNm = actualWavelength
            };
        }

        LogActualSettings(device, "开始采集");
        BeamProfilerLog.Write($"下发扫描设置：速度={speed:0.##} rps，采样={sampleCount}，分辨率={resolution:0.###} µm，" +
                              $"平均={settings.AverageCount}/{settings.AverageMode}，" +
                              $"自动增益={settings.AutoGain}，ROI={settings.UseRoi}，波长={actualWavelength:0.##} nm，" +
                              $"限幅={OfficialClipLevel * 100:0.##}%，计算区域=全 ROI 0~9000 µm");
    }

    /// <summary>
    /// 把驱动实际接受的关键参数读回来写日志。现场对比官方 Beam 时先看这一行，
    /// 能直接判断差异是“设置没下发”还是“扫描速度不稳定/光斑位置不同”。
    /// </summary>
    private void LogActualSettings(TLBP2 device, string stage)
    {
        try
        {
            var sb = new StringBuilder();
            sb.Append($"实际设置[{stage}]：");

            if (device.get_drum_speed(out var speed) == 0)
                sb.Append($"speed={speed:0.###}rps ");
            if (device.get_averaged_drum_speed(out var avgSpeed) == 0)
                sb.Append($"avgSpeed={avgSpeed:0.###}rps ");
            if (device.get_clip_level(out var clip) == 0)
                sb.Append($"clip={clip * 100:0.##}% ");
            if (device.get_auto_gain(out var autoGain) == 0)
                sb.Append($"autoGain={autoGain} ");
            if (device.get_use_roi(out var useRoi) == 0)
                sb.Append($"useRoi={useRoi} ");
            if (device.get_averaging(out var avgCount, out var avgMode) == 0)
                sb.Append($"avg={avgCount}/mode{avgMode} ");
            if (device.get_speed_correction(out var speedCorrection) == 0)
                sb.Append($"speedCorr={speedCorrection} ");
            if (device.get_position_correction(out var positionCorrection) == 0)
                sb.Append($"posCorr={positionCorrection} ");
            if (device.get_max_hold(out var maxHold) == 0)
                sb.Append($"maxHold={maxHold} ");

            var bandwidths = new double[4];
            if (device.get_bandwidths(bandwidths) == 0)
                sb.Append($"bw={string.Join("/", bandwidths.Select(v => v.ToString("0")))}kHz ");

            var gains = new byte[4];
            if (device.get_gains(gains, out var powerGain) == 0)
                sb.Append($"gain={string.Join("/", gains)}/power{powerGain} ");

            var used = new byte[4];
            var length = new byte[4];
            var width = new byte[4];
            var orientation = new byte[4];
            if (device.get_slit_parameter(used, length, width, orientation) == 0)
            {
                sb.Append("slits=");
                for (var i = 0; i < 4; i++)
                {
                    sb.Append($"#{i + 1}:{(used[i] != 0 ? "used" : "off")}/{width[i]}µm/{(orientation[i] == 1 ? "Y" : "X")} ");
                }
            }

            for (var i = 0; i < 4; i++)
            {
                var index = (byte)i;
                if (device.get_calculation_area(index, out var areaMode, out var areaClip,
                        out var left, out var right) == 0)
                {
                    sb.Append($"calc#{i + 1}={(areaMode ? "auto" : "manual")}/{areaClip * 100:0.##}%/" +
                              $"{left:0.#}~{right:0.#}µm ");
                }

                if (device.get_reference_position(index, out var preset, out var position) == 0)
                    sb.Append($"ref#{i + 1}=preset{preset}/{position:0.###}µm ");

                if (device.get_beam_width_correction(index, out var widthCorrection) == 0)
                    sb.Append($"widthCorr#{i + 1}={widthCorrection} ");

                if (device.get_scanning_method(index, out var scanningMethod) == 0)
                    sb.Append($"method#{i + 1}={(scanningMethod == 1 ? "knife" : "slit")} ");
            }

            BeamProfilerLog.Write(sb.ToString());
        }
        catch (Exception ex)
        {
            BeamProfilerLog.Write($"读取实际设置失败：{ex.GetType().Name} - {ex.Message}");
        }
    }

    private void DisconnectCore()
    {
        var wasConnected = _connected;
        var device = _device;
        _device = null;
        _info = null;
        _connected = false;
        _noDataStreak = 0;
        _hasProfilesEver = false;
        _loggedRawArrays = false;
        _lastProfilesAt = default;
        _displayHistory.Clear();
        _displayOffsets.Clear();

        if (device is not null)
        {
            try
            {
                device.Dispose();
            }
            catch
            {
                // 关闭设备失败不影响断开状态
            }
        }

        if (wasConnected)
        {
            BeamProfilerLog.Write("已断开 BP209");
            RaiseConnectionChanged();
        }
    }

    private BeamFrame? WaitNoData(bool statusOk, bool drumStable, bool drumUnstable, ushort status, string detail)
    {
        _noDataStreak++;

        if (_noDataStreak is 1 or 12)
        {
            BeamProfilerLog.Write(
                $"无扫描数据 #{_noDataStreak}: statusOk={statusOk}, status=0x{status:X4}, " +
                $"stable={drumStable}, unstable={drumUnstable}, {detail}");
        }

        // 连接后一直没有任何扫描时，自动重发一次扫描速度（有些现场设备空闲/刚上电时不会自己起转）
        if (_noDataStreak == 12 && !_hasProfilesEver && _device is { } device)
        {
            try
            {
                var settings = _settingsProvider().Clone();
                settings.Normalize();
                device.set_drum_speed_ex(settings.DrumSpeedRps, out _, out _);
                device.set_auto_gain(settings.AutoGain);
                BeamProfilerLog.Write($"自动重试：重新下发扫描速度 {settings.DrumSpeedRps:0.##} rps");
            }
            catch (Exception ex)
            {
                BeamProfilerLog.Write($"自动重试扫描速度失败：{ex.GetType().Name} - {ex.Message}");
            }
        }

        // 偶发“无新扫描”可短暂保留上一帧，但不能像之前那样等 2 秒：
        // 关光源时官方/原工程是立即变黑，这里 0.3 秒内没有新数据就返回等待帧。
        if (_hasProfilesEver && (DateTime.Now - _lastProfilesAt).TotalSeconds < 0.3)
            return null;

        var reason = !statusOk
            ? "设备状态未就绪"
            : drumUnstable
                ? "转鼓失稳"
                : !drumStable
                    ? "转鼓稳定中"
                    : "没有新扫描数据";

        var message = _noDataStreak >= 12
            ? "长时间没有扫描数据：请确认 BP209 转鼓在转动、Thorlabs Beam 已关闭；" +
              "可点「停止」再「开始」重新下发扫描速度"
            : $"{reason}，等待扫描数据…";

        return BeamFrame.Waiting(message) with { Device = _info };
    }

    private void RaiseConnectionChanged()
    {
        try
        {
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // 界面事件异常不影响设备状态
        }
    }

    private BeamFrame? AcquireCore()
    {
        var device = _device;
        if (device is null)
            return null;

        // 只把状态当作提示，不拿它阻挡取数：
        // 原工程 frmMain.GetMeasurement 也是不管鼓状态，直接调用 get_slit_scan_data。
        // 某些固件/刚启动时稳定位还没置位，但扫描数据已经可以读。
        ushort status = 0;
        var statusOk = false;
        try
        {
            statusOk = device.get_device_status(out status) >= 0;
        }
        catch
        {
            // 状态查询失败不影响取数；下面 get_slit_scan_data 会给出真正的错误
        }

        var drumStable = statusOk && (status & 0x0002) != 0;
        var drumUnstable = statusOk && (status & 0x0004) != 0;

        var slitData = new bp2_slit_data[4];
        var calculations = new bp2_calculations[4];
        var power = double.NaN;
        var powerSaturation = float.NaN;
        var rc = 0;

        try
        {
            rc = device.get_slit_scan_data(slitData, calculations, out power, out powerSaturation, null);
        }
        catch (ExternalException ex) when (IsNoNewData(ex))
        {
            return WaitNoData(statusOk, drumStable, drumUnstable, status, $"no-new-data 0x{ex.ErrorCode:X8}");
        }
        catch (ExternalException ex) when (IsSoftMeasurementError(ex))
        {
            // 数据已经填好，只是某个参数无效（例如光斑太弱导致宽度无效），继续显示原始曲线
            rc = ex.ErrorCode;
        }
        catch (Exception ex) when (ex.HResult == -2146233086)
        {
            // 官方 C# demo 对 get_slit_scan_data 的这个 HResult 也是忽略：
            // 某些扫描/计算溢出时本次数据不可用，下一轮再取。
            return WaitNoData(statusOk, drumStable, drumUnstable, status, $"HResult=0x{ex.HResult:X8}");
        }
        catch (Exception ex)
        {
            BeamProfilerLog.Write($"读取扫描数据异常：{ex.GetType().Name} - {ex.Message}");
            throw new BeamProfilerException(Translate(ex), ex);
        }

        if (rc < 0 && !IsSoftMeasurementErrorCode(rc))
            return WaitNoData(statusOk, drumStable, drumUnstable, status, $"rc=0x{rc:X8}");

        // knife-edge 重建：小光斑（<4 倍缝宽）时原始数据是积分曲线，重建后更接近真实高斯
        bp2_slit_data[]? knifeData = null;
        bp2_calculations[]? knifeCalculations = null;
        try
        {
            knifeData = new bp2_slit_data[4];
            knifeCalculations = new bp2_calculations[4];
            // 和 Thorlabs 官方 C# demo 一样传 null：对全部狭缝做 knife-edge 重建
            device.get_knife_edge_reconstruction(slitData, calculations, null, knifeData, knifeCalculations);
        }
        catch
        {
            knifeData = null;
            knifeCalculations = null;
        }

        var slits = new List<BeamSlitProfile>(4);
        var anyRawSignal = slitData.Any(HasSignal);
        if (!_loggedRawArrays && anyRawSignal)
        {
            _loggedRawArrays = true;
            for (var i = 0; i < 4; i++)
            {
                var rawMax = MaxIntensity(slitData[i]);
                var knifeMax = knifeData is not null ? MaxIntensity(knifeData[i]) : 0;
                BeamProfilerLog.Write(
                    $"原始数组 #{i + 1}: samples={slitData[i].SlitSampleCount}, rawMax={rawMax:0.###}, " +
                    $"knifeMax={knifeMax:0.###}, dark={slitData[i].SlitDarkLevel:0.###}, " +
                    $"calcPeakRaw={calculations[i].PeakIntensity:0.###}");
            }
        }

        for (var i = 0; i < 4; i++)
        {
            var raw = slitData[i];
            // 官方 C# demo 显示的是原始扫描数据；knife-edge 重建只作为兜底。
            // 之前优先用重建数组，某些固件下重建数组全 0，导致 2D/3D 全黑。
            var display = raw;
            if (!HasSignal(raw) && knifeData is not null && HasSignal(knifeData[i]))
                display = knifeData[i];

            var info = _info?.Slits.FirstOrDefault(s => s.Index == i);
            var orientation = info?.Orientation ?? (i % 2);
            var width = info?.WidthMicrons ?? (i < 2 ? 25 : 5);
            var method = ReadScanningMethod(device, i);

            var profile = BuildProfile(
                i, orientation, width, method, display, raw, calculations[i]);
            profile = ApplyDisplayOffset(profile);
            slits.Add(AverageForDisplay(profile));
        }

        var valid = slits.Any(s => s.HasData && s.Calculation.IsValid);
        var hasProfiles = slits.Any(s => s.HasData);
        if (hasProfiles)
        {
            if (!_hasProfilesEver)
            {
                BeamProfilerLog.Write(
                    "收到首帧扫描数据：" +
                    string.Join("；", slits.Select(s =>
                        $"#{s.SlitIndex + 1} {s.WidthMicrons}µm-{s.OrientationText} {s.ScanningMethod} " +
                        $"samples={s.SampleCount} valid={s.Calculation.IsValid}")));
            }

            _noDataStreak = 0;
            _hasProfilesEver = true;
            _lastProfilesAt = DateTime.Now;
        }

        // 状态栏的饱和度只取当前选中的狭缝对，避免未选中的另一对（例如 5 µm）
        // 把“AD 接近饱和”误报出来；官方 Beam 的结果表同样按活动狭缝对显示。
        var selectedWidth = _settingsProvider().SlitWidthMicrons;
        var selectedSlits = slits.Where(s => s.WidthMicrons == selectedWidth).ToList();
        if (selectedSlits.Count == 0)
            selectedSlits = slits;
        var saturation = selectedSlits
            .Where(s => s.HasData)
            .Select(s => s.Calculation.PeakIntensity)
            .DefaultIfEmpty(0)
            .Max();

        var targetSpeed = _info?.DrumSpeedRps ?? 0;
        var actualSpeed = ReadDouble(device.get_averaged_drum_speed, double.NaN);
        if (!double.IsFinite(actualSpeed) || actualSpeed <= 0)
            actualSpeed = ReadDouble(device.get_drum_speed, double.NaN);

        // 官方 Beam 在“实际转速 ≠ 目标转速”时状态栏会显示“扫描速率不稳定！”；
        // 此时手册 9.3.1 明确说明计算结果不可靠。这里用驱动状态位 + 0.1 rps 偏差复现同一提示。
        var speedUnstable = drumUnstable;
        if (double.IsFinite(actualSpeed) && actualSpeed > 0 && targetSpeed > 0
            && Math.Abs(actualSpeed - targetSpeed) > OfficialSpeedToleranceRps)
        {
            speedUnstable = true;
        }

        var speedDetail = double.IsFinite(actualSpeed) && actualSpeed > 0
            ? $"实际 {actualSpeed:0.00} / 目标 {targetSpeed:0.00} rps"
            : $"目标 {targetSpeed:0.00} rps";

        var statusText = !hasProfiles
            ? "没有有效光斑"
            : !valid
                ? "光斑信号弱或参数无效，请检查光路/增益"
                : speedUnstable
                    ? $"扫描速率不稳定！{speedDetail}；与官方 Beam 同一警告，计算结果不可靠"
                    : saturation >= 95
                        ? "AD 接近饱和，建议降低光强/增益"
                        : "测量正常";

        return new BeamFrame(
            DateTime.Now,
            valid,
            statusText,
            slits,
            double.IsFinite(power) ? power : double.NaN,
            double.IsFinite(powerSaturation) ? powerSaturation : double.NaN,
            targetSpeed,
            _info?.WavelengthNm ?? 0,
            _clipLevel,
            _info,
            actualSpeed,
            speedUnstable);
    }

    private static BeamSlitProfile BuildProfile(
        int index,
        int orientation,
        int width,
        string method,
        bp2_slit_data display,
        bp2_slit_data raw,
        bp2_calculations calculation)
    {
        var positions = CopySamples(display.SlitSamplesPositions, display.SlitSampleCount);
        var intensities = CopySamples(display.SlitSamplesIntensities, display.SlitSampleCount);
        var count = (ushort)Math.Min(positions.Length, intensities.Length);
        if (count == 0)
        {
            positions = CopySamples(raw.SlitSamplesPositions, raw.SlitSampleCount);
            intensities = CopySamples(raw.SlitSamplesIntensities, raw.SlitSampleCount);
            count = (ushort)Math.Min(positions.Length, intensities.Length);
        }

        if (positions.Length != intensities.Length)
        {
            var n = Math.Min(positions.Length, intensities.Length);
            Array.Resize(ref positions, n);
            Array.Resize(ref intensities, n);
            count = (ushort)n;
        }

        // 驱动的 peakIntensity 是 AD 数字量（官方 C# demo 也是这样换算百分比）：
        // 百分比 = peakDigits * 100 / (0x7AFF - darkLevel)。
        var peakPercent = (double)calculation.PeakIntensity;
        var darkLevel = raw.SlitDarkLevel;
        if (darkLevel >= 0 && darkLevel < 0x7AFF)
            peakPercent = calculation.PeakIntensity * 100.0 / (0x7AFF - darkLevel);
        if (!double.IsFinite(peakPercent) || peakPercent < 0)
            peakPercent = 0;

        // 官方 X 轴正方向与 TLBP2 驱动 PeakPosition/CentroidPos 的 X 符号相反：
        // 现场同一光斑官方 X=+240，驱动给 -240；Y 轴一致。只翻转 X 的位置类字段，
        // 宽度/高斯直径/强度保持正值不变。
        var xSign = orientation == 0 ? -1.0 : 1.0;

        var calc = new BeamCalculation(
            calculation.IsValid != 0,
            calculation.PeakPosition * xSign,
            peakPercent,
            calculation.CentroidPos * xSign,
            calculation.BeamWidthClip,
            calculation.Sigma,
            calculation.GaussianFitDiameter,
            calculation.GaussianFitCentroid * xSign,
            calculation.GaussianFitPercentage);

        return new BeamSlitProfile(
            index, orientation, width, method,
            positions, intensities,
            raw.SlitDarkLevel, count, calc);
    }

    /// <summary>
    /// 用驱动计算结果标定“局部采样位置 → 绝对坐标”的固定偏移。
    /// 这样 X 轴方向、传感器起点都与计算表的 PeakPosition/CentroidPos 一致；
    /// 只标定一次，不逐帧跟随质心，所以不会把 2D/3D 拉得乱跳。
    /// </summary>
    private BeamSlitProfile ApplyDisplayOffset(BeamSlitProfile profile)
    {
        if (!profile.Calculation.IsValid || !profile.HasData)
            return profile;

        if (!_displayOffsets.TryGetValue(profile.SlitIndex, out var offset))
        {
            // 弱光/噪声帧不参与标定，避免把偏移标错
            if (profile.Calculation.PeakIntensity < 0.3)
                return profile;

            var local = LocalPeakPosition(profile);
            if (!double.IsFinite(local))
                return profile;

            // 用峰值而不是质心标定：弱光/低增益时质心会被暗噪声拉偏（现场日志里
            // 同一台设备 gain=5 时 offset=-4105，gain=9 时才是 -4488），峰位稳定得多。
            offset = profile.Calculation.PeakPosition - local;
            if (!double.IsFinite(offset) || Math.Abs(offset) > 20000)
                return profile;

            // 全孔径 Y 传感器中心应在 -4500 附近；X 因驱动符号已翻转，offset 不再固定 -4500，
            // 不做这个检查。超出合理范围仍丢弃，由显示层固定映射兜底，后续强信号帧再标定。
            if (profile.SampleCount >= 7000 && profile.Orientation == 1
                && Math.Abs(offset + 4500.0) > 150.0)
                return profile;

            _displayOffsets[profile.SlitIndex] = offset;
            BeamProfilerLog.Write(
                $"显示坐标标定 #{profile.SlitIndex + 1} {profile.OrientationText}: " +
                $"offset={offset:0.###}µm（驱动 PeakPos={profile.Calculation.PeakPosition:0.###}，" +
                $"曲线峰位={local:0.###}）");
        }

        return profile with { DisplayOffsetMicrons = offset };
    }

    private static double LocalWeightedCentroid(BeamSlitProfile profile)
    {
        var n = Math.Min(profile.Positions.Length, profile.Intensities.Length);
        var sum = 0.0;
        var weighted = 0.0;
        for (var i = 0; i < n; i++)
        {
            var v = Math.Max(0, profile.Intensities[i]);
            sum += v;
            weighted += v * profile.Positions[i];
        }

        return sum > 1e-12 ? weighted / sum : double.NaN;
    }

    private static double LocalPeakPosition(BeamSlitProfile profile)
    {
        var n = Math.Min(profile.Positions.Length, profile.Intensities.Length);
        if (n == 0)
            return double.NaN;

        var index = 0;
        for (var i = 1; i < n; i++)
        {
            if (profile.Intensities[i] > profile.Intensities[index])
                index = i;
        }

        return profile.Positions[index];
    }

    /// <summary>
    /// 只对“显示用”的曲线做短滚动平均，计算表仍用当前帧的驱动结果。
    /// 这样既保留官方峰值/宽度，又不会让 5 µm 弱光单帧噪声把 2D/3D 拉得乱跳。
    /// </summary>
    private BeamSlitProfile AverageForDisplay(BeamSlitProfile profile)
    {
        if (profile.Positions.Length < 2 || profile.Intensities.Length < 2)
            return profile;

        // 关光/无有效光斑时立即丢弃显示历史，不能把上一帧的亮斑平均进来。
        if (!profile.Calculation.IsValid || !profile.HasData)
        {
            _displayHistory.Remove(profile.SlitIndex);
            return profile;
        }

        var currentMax = 0.0;
        for (var i = 0; i < profile.Intensities.Length; i++)
            currentMax = Math.Max(currentMax, profile.Intensities[i]);

        if (!_displayHistory.TryGetValue(profile.SlitIndex, out var history))
        {
            history = new List<BeamSlitProfile>(DisplayAverageFrames);
            _displayHistory[profile.SlitIndex] = history;
        }

        // 采样点数/坐标网格变了（例如 ROI 或狭缝切换），历史不能混用
        if (history.Count > 0 && history[^1].Positions.Length != profile.Positions.Length)
            history.Clear();

        // 亮度突然掉到上一帧的 20% 以下：视为关光/挡光，清历史，避免亮斑拖影
        if (history.Count > 0)
        {
            var lastMax = 0.0;
            foreach (var v in history[^1].Intensities)
                lastMax = Math.Max(lastMax, v);
            if (lastMax > 0 && currentMax < lastMax * 0.2)
                history.Clear();
        }

        history.Add(profile);
        while (history.Count > DisplayAverageFrames)
            history.RemoveAt(0);

        if (history.Count < 2)
            return profile;

        var count = history.Min(p => Math.Min(p.Positions.Length, p.Intensities.Length));
        if (count < 2)
            return profile;

        var positions = new double[count];
        var intensities = new double[count];
        foreach (var item in history)
        {
            for (var i = 0; i < count; i++)
            {
                positions[i] += item.Positions[i];
                intensities[i] += item.Intensities[i];
            }
        }

        var scale = 1.0 / history.Count;
        for (var i = 0; i < count; i++)
        {
            positions[i] *= scale;
            intensities[i] *= scale;
        }

        return profile with { Positions = positions, Intensities = intensities };
    }

    private static double[] CopySamples(float[]? source, ushort count)
    {
        if (source is null || source.Length == 0 || count == 0)
            return Array.Empty<double>();

        var n = Math.Min((int)count, source.Length);
        var result = new double[n];
        for (var i = 0; i < n; i++)
            result[i] = source[i];
        return result;
    }

    private static bool HasSamples(bp2_slit_data data)
        => data.SlitSampleCount > 0
           && data.SlitSamplesPositions is { Length: > 1 }
           && data.SlitSamplesIntensities is { Length: > 1 };

    private static bool HasSignal(bp2_slit_data data)
    {
        if (!HasSamples(data))
            return false;

        var n = Math.Min((int)data.SlitSampleCount, data.SlitSamplesIntensities.Length);
        for (var i = 0; i < n; i++)
        {
            var value = data.SlitSamplesIntensities[i];
            if (float.IsFinite(value) && value > 0)
                return true;
        }

        return false;
    }

    private static double MaxIntensity(bp2_slit_data data)
    {
        if (data.SlitSamplesIntensities is null || data.SlitSamplesIntensities.Length == 0)
            return 0;

        var n = data.SlitSampleCount > 0
            ? Math.Min((int)data.SlitSampleCount, data.SlitSamplesIntensities.Length)
            : data.SlitSamplesIntensities.Length;

        var max = 0.0;
        for (var i = 0; i < n; i++)
        {
            var value = data.SlitSamplesIntensities[i];
            if (float.IsFinite(value) && value > max)
                max = value;
        }

        return max;
    }

    private static string ReadScanningMethod(TLBP2 device, int index)
    {
        try
        {
            var rc = device.get_scanning_method((byte)index, out var method);
            return rc == 0 && method == 1 ? "Knife Edge" : "Slit Scanning";
        }
        catch
        {
            return "Slit Scanning";
        }
    }

    // ---------------- 小工具 ----------------

    private static string ReadText(Func<StringBuilder, int> call)
    {
        try
        {
            var sb = new StringBuilder(256);
            return call(sb) == 0 ? sb.ToString().Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static double ReadDouble(GetDouble call, double fallback)
    {
        try
        {
            return call(out var value) == 0 ? value : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private delegate int GetDouble(out double value);

    private static void TryIgnore(Action action)
    {
        try
        {
            action();
        }
        catch
        {
            // 可选设置失败不阻断连接
        }
    }

    private static bool IsResourceNotFound(ExternalException ex)
        => ex.ErrorCode == unchecked((int)0xBFFF0011);

    private static bool IsNoNewData(ExternalException ex)
        => ex.ErrorCode == unchecked((int)0xBFFC0900);

    private static bool IsSoftMeasurementError(ExternalException ex)
        => IsSoftMeasurementErrorCode(ex.ErrorCode);

    private static bool IsSoftMeasurementErrorCode(int code)
        => code is unchecked((int)0xBFFC09A0) or unchecked((int)0xBFFC09A1) or unchecked((int)0xBFFC0908);

    private static string Translate(Exception ex)
    {
        if (ex is BeamProfilerException bpe)
            return bpe.Message;

        if (ex is DllNotFoundException)
            return "未找到 TLBP2 驱动 DLL。请安装 Thorlabs Beam（含 TLBP2 驱动），确认 IVI VISA 的 Bin 目录在 PATH 中。";

        if (ex is BadImageFormatException)
            return $"TLBP2 驱动位宽与程序不匹配（当前 {(Environment.Is64BitProcess ? "x64" : "x86")}）。" +
                   "请使用与 Thorlabs Beam 安装一致的 x86/x64 版本。";

        if (ex is FileNotFoundException || ex is TypeLoadException)
            return "未找到 Thorlabs.TLBP2 互操作程序集，请确认发布目录中包含 Thorlabs.TLBP2_*.Interop.dll。";

        if (ex is ExternalException ext)
        {
            if (ext.ErrorCode == unchecked((int)0xBFFF0011))
                return "未检测到 BP209。请确认 USB 已连接、Thorlabs Beam 驱动已安装，并且 Thorlabs Beam 软件没有占用设备。";
            if (ext.ErrorCode == unchecked((int)0xBFFF0015))
                return "BP209 被其它程序占用（例如 Thorlabs Beam 已打开）。请关闭 Thorlabs Beam 后重试。";
            return $"BP209 驱动返回错误 0x{ext.ErrorCode:X8}：{ext.Message}";
        }

        return $"BP209 操作失败：{ex.Message}";
    }
}
