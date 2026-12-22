using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Input;

namespace AwgWpf.OpticalSwitch;

/// <summary>
/// 光开关串口协议。命令与旧工程 RyPublic.SetOSWCH 保持一致：
/// 光泰：&lt;OSW01_OUT_0N&gt;；光泰-AA：&lt;OSW01_OUT_AA_0N&gt;；
/// ZWD：先关闭所有 OUTP:SWn:OFF，再打开目标 OUTP:SWn:ON。
/// </summary>
public static class OpticalSwitchProtocols
{
    public const string GuangTai1x4 = "光泰 1x4";
    public const string GuangTaiAA1x4 = "光泰-AA 1x4";
    public const string GuangTai1x2 = "光泰 1x2";
    public const string Zwd9600 = "ZWD9600";
    public const string Zwd115200 = "ZWD115200";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        GuangTai1x4,
        GuangTaiAA1x4,
        GuangTai1x2,
        Zwd9600,
        Zwd115200
    };

    public static bool IsSupported(string? protocol)
        => !string.IsNullOrWhiteSpace(protocol) && All.Contains(protocol, StringComparer.OrdinalIgnoreCase);

    public static bool IsZwd(string? protocol)
        => string.Equals(protocol, Zwd9600, StringComparison.OrdinalIgnoreCase)
           || string.Equals(protocol, Zwd115200, StringComparison.OrdinalIgnoreCase);

    public static int BaudRate(string? protocol)
        => string.Equals(protocol, Zwd115200, StringComparison.OrdinalIgnoreCase) ? 115200 : 9600;

    public static int DefaultChannelCount(string? protocol)
        => string.Equals(protocol, GuangTai1x2, StringComparison.OrdinalIgnoreCase) ? 2 : 4;

    public static string Normalize(string? protocol)
        => IsSupported(protocol) ? All.First(p => string.Equals(p, protocol, StringComparison.OrdinalIgnoreCase)) : GuangTai1x4;
}

/// <summary>光开关连接、通道和快捷键设置（Configuration\OpticalSwitch.ini）。</summary>
public sealed class OpticalSwitchSettings
{
    /// 串口号（COM 口名）。
    public string PortName { get; set; } = "";

    /// 设备协议名称（见对应 XxxProtocols 常量表）。
    public string Protocol { get; set; } = OpticalSwitchProtocols.GuangTai1x4;

    /// 程序启动时是否自动连接设备。
    public bool AutoConnect { get; set; } = true;

    /// 可用通道数。
    public int ChannelCount { get; set; } = 4;

    /// 上次使用的通道（下次启动恢复）。
    public int LastChannel { get; set; } = 1;

    /// <summary>通道 1~8 的快捷键字符串，例如 Ctrl+Alt+1。</summary>
    public string[] Hotkeys { get; set; } = CreateDefaultHotkeys();

    public OpticalSwitchSettings Clone()
    {
        var clone = (OpticalSwitchSettings)MemberwiseClone();
        clone.Hotkeys = (string[])Hotkeys.Clone();
        return clone;
    }

    public void Normalize()
    {
        PortName = PortName?.Trim() ?? "";
        Protocol = OpticalSwitchProtocols.Normalize(Protocol);
        ChannelCount = Math.Clamp(ChannelCount, 1, 8);
        if (string.Equals(Protocol, OpticalSwitchProtocols.GuangTai1x2, StringComparison.OrdinalIgnoreCase))
            ChannelCount = Math.Min(ChannelCount, 2);
        LastChannel = Math.Clamp(LastChannel, 1, ChannelCount);

        if (Hotkeys is null || Hotkeys.Length != 8)
        {
            var old = Hotkeys ?? Array.Empty<string>();
            Hotkeys = CreateDefaultHotkeys();
            for (var i = 0; i < Math.Min(old.Length, Hotkeys.Length); i++)
                Hotkeys[i] = old[i] ?? "";
        }

        for (var i = 0; i < Hotkeys.Length; i++)
            Hotkeys[i] = Hotkeys[i]?.Trim() ?? "";
    }

    public static string[] CreateDefaultHotkeys()
    {
        var result = new string[8];
        for (var i = 0; i < result.Length; i++)
            result[i] = $"Ctrl+Alt+{i + 1}";
        return result;
    }
}

/// <summary>快捷键字符串的解析/比较（应用内快捷键，不注册系统级热键）。</summary>
public static class OpticalSwitchHotkey
{
    public static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(4);
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(FormatKey(key));
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var tokens = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return false;

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
                || token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModifierKeys.Control;
            else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModifierKeys.Alt;
            else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModifierKeys.Shift;
            else if (token.Equals("Win", StringComparison.OrdinalIgnoreCase)
                     || token.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                modifiers |= ModifierKeys.Windows;
            else
                key = ParseKey(token);
        }

        return key != Key.None;
    }

    public static bool Matches(string? text, ModifierKeys modifiers, Key key)
    {
        if (!TryParse(text, out var requiredModifiers, out var requiredKey))
            return false;

        return requiredKey == key && requiredModifiers == modifiers;
    }

    private static string FormatKey(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (key - Key.NumPad0),
        Key.OemPlus => "=",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        _ => key.ToString()
    };

    private static Key ParseKey(string text)
    {
        if (text.Length == 1 && char.IsDigit(text[0]))
            return Key.D0 + (text[0] - '0');

        if (text.StartsWith("Num", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text[3..], out var numPad) && numPad is >= 0 and <= 9)
            return Key.NumPad0 + numPad;

        if (Enum.TryParse<Key>(text, true, out var key))
            return key;

        return Key.None;
    }
}

/// <summary>用程序目录 Configuration\OpticalSwitch.ini 保存光开关设置。</summary>
public sealed class OpticalSwitchSettingsStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public OpticalSwitchSettingsStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("OpticalSwitch.ini");

    public OpticalSwitchSettings Load()
    {
        var settings = new OpticalSwitchSettings();
        if (!File.Exists(Path))
        {
            settings.Normalize();
            return settings;
        }

        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('['))
                    continue;

                var idx = line.IndexOf('=');
                if (idx <= 0)
                    continue;

                Apply(settings, line[..idx].Trim(), line[(idx + 1)..].Trim());
            }
        }
        catch
        {
            // 配置损坏时使用默认值
        }

        settings.Normalize();
        return settings;
    }

    public void Save(OpticalSwitchSettings settings)
    {
        settings.Normalize();
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 光开关设置");
        sb.AppendLine("; 串口参数：光泰/ZWD9600 = 9600-8-N-1，ZWD115200 = 115200-8-N-1");
        sb.AppendLine();
        sb.AppendLine($"串口={settings.PortName}");
        sb.AppendLine($"协议={settings.Protocol}");
        sb.AppendLine($"自动连接={(settings.AutoConnect ? "是" : "否")}");
        sb.AppendLine($"通道数={settings.ChannelCount}");
        sb.AppendLine($"上次通道={settings.LastChannel}");
        for (var i = 0; i < settings.Hotkeys.Length; i++)
            sb.AppendLine($"快捷键{i + 1}={settings.Hotkeys[i]}");

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(OpticalSwitchSettings settings, string key, string value)
    {
        switch (key)
        {
            case "串口":
                settings.PortName = value;
                break;
            case "协议":
                settings.Protocol = value;
                break;
            case "自动连接":
                settings.AutoConnect = ParseBool(value, true);
                break;
            case "通道数":
                if (int.TryParse(value, out var count))
                    settings.ChannelCount = count;
                break;
            case "上次通道":
                if (int.TryParse(value, out var channel))
                    settings.LastChannel = channel;
                break;
            default:
                if (key.StartsWith("快捷键", StringComparison.Ordinal)
                    && int.TryParse(key[3..], out var index)
                    && index is >= 1 and <= 8)
                {
                    settings.Hotkeys[index - 1] = value;
                }
                break;
        }
    }

    private static bool ParseBool(string value, bool fallback)
    {
        var text = value.Trim();
        if (text.Equals("是", StringComparison.OrdinalIgnoreCase) || text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text == "1")
            return true;
        if (text.Equals("否", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase)
            || text == "0")
            return false;
        return fallback;
    }
}
