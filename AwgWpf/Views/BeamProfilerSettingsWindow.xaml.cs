using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AwgWpf.Beam;

namespace AwgWpf.Views;

/// 光束分析仪设置窗口：配置设备资源与采集参数。
public partial class BeamProfilerSettingsWindow : Window
{
    private readonly BeamProfilerSettings _settings;

    /// 构造窗口并初始化组件。
    public BeamProfilerSettingsWindow()
    {
        InitializeComponent();
        DataContext = this;

        _settings = BeamProfilerHub.Settings;
        LoadToUi(_settings);
    }

    /// 配置文件路径（界面显示用）。
    public string ConfigPath => BeamProfilerHub.ConfigPath;

    private void LoadToUi(BeamProfilerSettings settings)
    {
        SpeedBox.Text = settings.DrumSpeedRps.ToString("0.##", CultureInfo.CurrentCulture);
        SlitCombo.SelectedIndex = settings.SlitWidthMicrons == 5 ? 1 : 0;
        AverageBox.Text = settings.AverageCount.ToString(CultureInfo.CurrentCulture);
        AverageModeCombo.SelectedIndex = settings.AverageMode == 1 ? 1 : 0;
        WavelengthBox.Text = settings.WavelengthNm.ToString("0.##", CultureInfo.CurrentCulture);
        PollBox.Text = settings.PollMs.ToString(CultureInfo.CurrentCulture);
        DisplayRangeBox.Text = settings.DisplayRangeMicrons.ToString("0.##", CultureInfo.CurrentCulture);
        ColorMapCombo.SelectedIndex = string.Equals(settings.ColorMap, "Gray", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        AutoGainCheck.IsChecked = settings.AutoGain;
        RoiCheck.IsChecked = settings.UseRoi;
        AutoConnectCheck.IsChecked = settings.AutoConnect;
        AutoStartCheck.IsChecked = settings.AutoStart;
    }

    private void BtnDefaults_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new BeamProfilerSettings { Resource = _settings.Resource };
        LoadToUi(defaults);
    }

    private async void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!TryParseDouble(SpeedBox.Text, out var speed) || !double.IsFinite(speed) || speed is < 2 or > 20)
        {
            MessageBox.Show("扫描速度请填 2–20 rps。", "BP209 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(AverageBox.Text.Trim(), out var average) || average is < 1 or > 100)
        {
            MessageBox.Show("平均次数请填 1–100。", "BP209 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseDouble(WavelengthBox.Text, out var wavelength)
            || !double.IsFinite(wavelength)
            || (wavelength > 0 && wavelength is < 200 or > 2000))
        {
            MessageBox.Show("波长请填 0（使用设备当前值）或 200–2000 nm。", "BP209 设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!int.TryParse(PollBox.Text.Trim(), out var poll) || poll is < 50 or > 1000)
        {
            MessageBox.Show("刷新间隔请填 50–1000 ms。", "BP209 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseDouble(DisplayRangeBox.Text, out var displayRange)
            || !double.IsFinite(displayRange)
            || (displayRange > 0 && displayRange is < 500 or > 10000))
        {
            MessageBox.Show("显示范围请填 0（自动）或 500–10000 µm（半宽）。BP209 9mm 孔径最大 ±4500 µm。",
                "BP209 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var updated = new BeamProfilerSettings
        {
            Resource = _settings.Resource,
            DrumSpeedRps = speed,
            SlitWidthMicrons = SlitCombo.SelectedIndex == 1 ? 5 : 25,
            AverageCount = average,
            AverageMode = AverageModeCombo.SelectedIndex == 1 ? 1 : 0,
            AutoGain = AutoGainCheck.IsChecked == true,
            UseRoi = RoiCheck.IsChecked == true,
            WavelengthNm = wavelength,
            PollMs = poll,
            DisplayRangeMicrons = displayRange,
            ColorMap = ColorMapCombo.SelectedIndex == 1 ? "Gray" : "Rainbow",
            AutoConnect = AutoConnectCheck.IsChecked == true,
            AutoStart = AutoStartCheck.IsChecked == true
        };

        try
        {
            if (sender is Button button)
                button.IsEnabled = false;
            await BeamProfilerHub.UpdateSettingsAsync(updated);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"保存 BP209 设置或下发到设备失败：{ex.Message}",
                "BP209 设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (sender is Button button)
                button.IsEnabled = true;
        }
    }

    private static bool TryParseDouble(string text, out double value)
        => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
