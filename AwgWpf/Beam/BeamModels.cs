namespace AwgWpf.Beam;

/// <summary>BP209 的一台设备（VISA 资源字符串，例如 USB0::0x1313::0x8039::...::INSTR）。</summary>
public sealed record BeamDeviceDescriptor(string ResourceString)
{
    /// 设备显示名：资源串为空时显示占位符。
    public string Display => string.IsNullOrWhiteSpace(ResourceString) ? "(未知资源)" : ResourceString;
}

/// <summary>BP209 鼓轮上的一个狭缝：25µm/5µm，方向 X/Y。</summary>
public sealed record BeamSlitInfo(int Index, bool Used, int LengthMm, int WidthMicrons, int Orientation)
{
    /// 狭缝方向文本：1=Y，其余=X。
    public string OrientationText => Orientation == 1 ? "Y" : "X";

    /// 狭缝显示文本：序号(1基) + 宽度 + 方向，不可用时标注。
    public string Display => $"#{Index + 1} {WidthMicrons}µm {OrientationText}" + (Used ? "" : "（不可用）");
}

/// <summary>连接成功后读取到的设备信息。</summary>
public sealed record BeamDeviceInfo(
    string ResourceString,
    string InstrumentName,
    string SerialNumber,
    string DriverVersion,
    string FirmwareVersion,
    double WavelengthNm,
    double WavelengthMinNm,
    double WavelengthMaxNm,
    double DrumSpeedRps,
    double DrumSpeedMinRps,
    double DrumSpeedMaxRps,
    int SampleCount,
    double SampleResolutionMicrons,
    IReadOnlyList<BeamSlitInfo> Slits,
    bool IsSimulated = false)
{
    /// 设备显示名：仪器名 + 序列号（仪器名为空时回退为 Thorlabs BP209）。
    public string DisplayName
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(InstrumentName) ? "Thorlabs BP209" : InstrumentName;
            return string.IsNullOrWhiteSpace(SerialNumber) ? name : $"{name} · {SerialNumber}";
        }
    }

    /// 按狭缝宽度与方向找可用狭缝（Used=true 且宽度/方向精确匹配）。
    public BeamSlitInfo? FindSlit(int widthMicrons, int orientation)
        => Slits.FirstOrDefault(s => s.Used && s.WidthMicrons == widthMicrons && s.Orientation == orientation);
}

/// <summary>
/// 驱动对一个狭缝计算出的结果（对应 TLBP2 的 BP2_CALCULATIONS）。
/// PeakIntensity 已从驱动 AD 数字量换算成百分比（0~100+）。
/// </summary>
public sealed record BeamCalculation(
    bool IsValid,
    double PeakPosition,
    double PeakIntensity,
    double CentroidPosition,
    double BeamWidthClip,
    double Sigma,
    double GaussianFitDiameter,
    double GaussianFitCentroid,
    double GaussianFitPercentage)
{
    /// 4σ 光束宽度 = 高斯拟合 σ × 4；σ≤0 时返回 NaN。
    public double FourSigmaWidth => Sigma > 0 ? Sigma * 4.0 : double.NaN;

    /// 空结果单例：IsValid=false，各字段为 0。
    public static BeamCalculation Empty { get; } = new(false, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>一个狭缝的扫描曲线（用于显示；可能来自 knife-edge 重建）。</summary>
public sealed record BeamSlitProfile(
    int SlitIndex,
    int Orientation,
    int WidthMicrons,
    string ScanningMethod,
    double[] Positions,
    double[] Intensities,
    float DarkLevel,
    ushort SampleCount,
    BeamCalculation Calculation)
{
    /// 狭缝方向文本：1=Y，其余=X。
    public string OrientationText => Orientation == 1 ? "Y" : "X";

    /// <summary>
    /// 显示坐标 = 驱动局部位置 + 此偏移。由“驱动 PeakPosition - 曲线峰位”标定一次，
    /// 同时处理传感器起点和 X/Y 方向；不逐帧跟随，避免 2D/3D 跳动。
    /// NaN 表示尚未标定，由显示层退回固定 -4500。
    /// </summary>
    public double DisplayOffsetMicrons { get; init; } = double.NaN;

    /// 是否有可显示的扫描曲线：位置/强度至少 2 点，且存在有限的正强度值。
    public bool HasData
        => Positions.Length >= 2
           && Intensities.Length >= 2
           && Intensities.Any(v => double.IsFinite(v) && v > 0);

    /// 峰值位置（透传驱动计算结果）。
    public double PeakPosition => Calculation.PeakPosition;

    /// 质心位置（透传驱动计算结果）。
    public double CentroidPosition => Calculation.CentroidPosition;
}

/// <summary>一帧 BP209 测量（4 个狭缝 + 功率 + 设备状态）。</summary>
public sealed record BeamFrame(
    DateTime Timestamp,
    bool Valid,
    string Status,
    IReadOnlyList<BeamSlitProfile> Slits,
    double PowerMw,
    double PowerSaturation,
    double DrumSpeedRps,
    double WavelengthNm,
    double ClipLevel,
    BeamDeviceInfo? Device,
    double ActualDrumSpeedRps = double.NaN,
    bool SpeedUnstable = false)
{
    /// 该帧是否至少有一条有效狭缝曲线。
    public bool HasAnyProfile => Slits.Any(s => s.HasData);

    /// 功率 dBm：由 mW 换算，功率≤0 时返回 NaN。
    public double PowerDbm => PowerMw > 0 ? 10.0 * Math.Log10(PowerMw) : double.NaN;

    /// 鼓轮转速详情：可读到实际转速时显示"实际/目标"，否则只显示目标。
    public string DrumSpeedDetail
    {
        get
        {
            if (!double.IsFinite(ActualDrumSpeedRps) || ActualDrumSpeedRps <= 0)
                return double.IsFinite(DrumSpeedRps) && DrumSpeedRps > 0 ? $"目标 {DrumSpeedRps:0.00} rps" : "—";

            return $"实际 {ActualDrumSpeedRps:0.00} / 目标 {DrumSpeedRps:0.00} rps";
        }
    }

    /// <summary>按“狭缝宽度 + 方向”找曲线；找不到时退到任意宽度。</summary>
    public BeamSlitProfile? FindProfile(int widthMicrons, int orientation)
    {
        var hit = Slits.FirstOrDefault(s => s.WidthMicrons == widthMicrons && s.Orientation == orientation && s.HasData);
        hit ??= Slits.FirstOrDefault(s => s.Orientation == orientation && s.HasData);
        return hit;
    }

    /// 构造一帧"等待中"占位数据：全 NaN、无曲线，供界面在设备未就绪时显示。
    public static BeamFrame Waiting(string status) => new(
        DateTime.Now, false, status, Array.Empty<BeamSlitProfile>(),
        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, null);
}
