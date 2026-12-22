using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>
/// 电爪（2 位式，IO 驱动）的配置：对应原工程的 `DZReset / DZOpen / DZClose`。
/// <para>
/// 原工程的时序（frmMain.cs 51889~51983）：
///   使能复位：脉冲「复位」→ 拉高「使能」→ 等 2 秒 → 选「步1」→ 脉冲「回零」→ 等「运行」结束且「到位」
///   夹持/松开：脉冲「运行」→ 等「运行」结束且「到位」→ 期间「不报警」为假就报“报警，请复位”
/// </para>
/// <para>
/// 原工程里 DZOpen 和 DZClose 的代码是**一模一样**的（都没动步1/步2），
/// 所以“夹持”和“张开”实际上靠步位选择 —— 这里补上：先按 <see cref="ClampUseStep2"/>
/// 选好步位，再脉冲「运行」。
/// </para>
/// </summary>
public sealed class GripperProfile
{
    /// 名称。
    public string Name { get; set; } = "电爪1";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    // ---------------- 输出（IO 功能名） ----------------

    /// <summary>步1 输出（电爪位置选择 1）。</summary>
    public string OutStep1 { get; set; } = "电爪步1";

    /// <summary>步2 输出。</summary>
    public string OutStep2 { get; set; } = "电爪步2";

    /// <summary>回零输出。</summary>
    public string OutHome { get; set; } = "电爪回零";

    /// <summary>运行输出（脉冲一下＝执行一次动作）。</summary>
    public string OutRun { get; set; } = "电爪运行";

    /// <summary>复位输出。</summary>
    public string OutReset { get; set; } = "电爪复位";

    /// <summary>使能输出。</summary>
    public string OutEnable { get; set; } = "电爪使能";

    // ---------------- 输入（IO 功能名，可留空） ----------------

    /// <summary>输入：电爪运行中（用于判断动作结束）。</summary>
    public string InRun { get; set; } = "电爪运行";

    /// <summary>输入：电爪到位。</summary>
    public string InDone { get; set; } = "电爪到位信号";

    /// <summary>输入：电爪不报警（为假 → 报警）。</summary>
    public string InAlarm { get; set; } = "电爪不报警";

    /// <summary>输入：电爪复位完成信号（可留空）。</summary>
    public string InReset { get; set; } = "电爪复位信号";

    /// <summary>输入：电爪已使能（可留空；留空就不检查）。</summary>
    public string InEnable { get; set; } = "";

    // ---------------- 动作 ----------------

    /// <summary>
    /// 步位编码（2 位式电爪的位置选择）：bit0 = 步1，bit1 = 步2。
    /// 0 = 都不选、1 = 只步1、2 = 只步2、3 = 步1+步2。
    /// <para>
    /// 原工程只用了「步1 开 / 步2 关」一种组合，所以“夹持/松开”分不开；
    /// 这里两个动作各给一个编码，4 种都能试，不用改接线。
    /// </para>
    /// </summary>
    public int ClampCode { get; set; } = 1;

    /// <summary>松开用的步位编码（含义同 <see cref="ClampCode"/>）。</summary>
    public int ReleaseCode { get; set; } = 2;

    /// <summary>兼容老配置：夹持用步2 = 编码 2（同时松开用编码 1）。</summary>
    public bool ClampUseStep2
    {
        get => ClampCode == 2;
        set
        {
            if (!value)
                return;
            ClampCode = 2;
            ReleaseCode = 1;
        }
    }

    /// 夹紧动作代码文本。
    public string ClampCodeText => CodeText(ClampCode);

    /// 松开动作代码文本。
    public string OpenCodeText => CodeText(ReleaseCode);

    /// 把动作代码编码转成中文文本。
    public static string CodeText(int code) => (code & 3) switch
    {
        1 => "步1",
        2 => "步2",
        3 => "步1+步2",
        _ => "都不选"
    };

    /// 从文本解析动作代码。
    public static int ParseCode(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return 0;

        var number = value.Contains("1", StringComparison.Ordinal) || value.Contains("步1", StringComparison.Ordinal);
        var number2 = value.Contains("2", StringComparison.Ordinal) || value.Contains("步2", StringComparison.Ordinal);

        if (value.Contains("都不", StringComparison.Ordinal) || value.Contains("全不", StringComparison.Ordinal))
            return 0;
        if (value.Contains("+", StringComparison.Ordinal) || value.Contains("和", StringComparison.Ordinal)
            || value.Contains("都选", StringComparison.Ordinal))
            return 3;

        return number2 ? 2 : number ? 1 : 0;
    }

    // ---------------- 时序 ----------------

    /// <summary>使能后等待（ms）：原工程是 2000。</summary>
    public int EnableWaitMs { get; set; } = 2000;

    /// <summary>复位脉冲宽度（ms）。</summary>
    public int ResetPulseMs { get; set; } = 300;

    /// <summary>运行脉冲：先拉低多久（ms），原工程 50。</summary>
    public int RunGapMs { get; set; } = 50;

    /// <summary>运行脉冲：拉高多久（ms），原工程 50。</summary>
    public int RunPulseMs { get; set; } = 50;

    /// <summary>等「到位」的超时（ms）。</summary>
    public int MoveTimeoutMs { get; set; } = 8000;

    /// <summary>
    /// 等「动作启动」的超时（ms）：脉冲后最多等这么久看「运行」变有效 / 「到位」落下。
    /// <para>
    /// 现场 11:21 的坑：上一位置的「到位」还是有效、「运行」无效，脉冲后第一读就以为“已经完成”，
    /// 305ms 就返回，电爪根本没动。加了这一步，没启动就直接报“电爪没动”，不会再假成功。
    /// </para>
    /// </summary>
    public int StartTimeoutMs { get; set; } = 1500;

    /// <summary>等「回零」的超时（ms），原工程没超时保护，这里给 15 秒。</summary>
    public int HomeTimeoutMs { get; set; } = 15000;

    /// <summary>动作完成后额外等待（ms），让机械/工件稳一下。</summary>
    public int SettleMs { get; set; } = 100;

    /// <summary>没配「到位」输入时的固定等待（ms）。</summary>
    public int NoDoneWaitMs { get; set; } = 1500;

    // ---------------- 保护 ----------------

    /// <summary>检测到报警就中止并报错（不勾只记日志）。</summary>
    public bool AbortOnAlarm { get; set; } = true;

    /// <summary>
    /// 报警宽限（ms）：脉冲「运行」之后先不判报警。
    /// <para>
    /// 现场 11:12 的日志就是被这个坑掉的：脉冲后**立刻**读「电爪不报警」，
    /// 电爪刚启动时这个信号会抖一下（或本来就在跳变），于是每次都被判成报警。
    /// 给 300ms 宽限、并且要连续几次无效才算数，就不会误报。
    /// </para>
    /// </summary>
    public int AlarmGraceMs { get; set; } = 300;

    /// <summary>连续多少次读到「不报警 = 无效」才算真报警（默认 3 次 × 50ms = 150ms）。</summary>
    public int AlarmConfirmCount { get; set; } = 3;

    /// <summary>完全不检查报警输入（现场没接 / 接错 / 只当参考时勾上）。</summary>
    public bool IgnoreAlarm { get; set; }

    /// <summary>必须等到「到位」才判成功（不勾只看运行结束）。</summary>
    public bool RequireDone { get; set; } = true;

    /// <summary>使能后必须读到「已使能」输入（配了 InEnable 时才生效）。</summary>
    public bool RequireEnableFeedback { get; set; }





    /// 生成可读的描述文本。
    public string Describe()
        => $"{Name}：夹持步位={ClampCodeText}/松开步位={OpenCodeText}，" +
           $"使能等 {EnableWaitMs}ms、运行脉冲 {RunPulseMs}ms、到位超时 {MoveTimeoutMs}ms" +
           (RequireDone ? "" : "（不看到位信号）") +
           (IgnoreAlarm ? "（不看报警输入）" : $"、报警宽限 {AlarmGraceMs}ms");

    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";

    /// 深拷贝。
    public GripperProfile Clone() => (GripperProfile)MemberwiseClone();
}

/// <summary>Gripper.ini 读写（单段 [电爪]，一台设备一套参数）。</summary>
public sealed class GripperStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public GripperStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("Gripper.ini");

    public GripperProfile Load()
    {
        var profile = new GripperProfile();
        if (!File.Exists(Path))
            return profile;

        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('['))
                    continue;

                var index = line.IndexOf('=');
                if (index <= 0)
                    continue;

                Apply(profile, line[..index].Trim(), line[(index + 1)..].Trim());
            }
        }
        catch
        {
            // 读不出来就用默认值（页面能正常打开，保存时重建文件）
        }

        return profile;
    }

    public void Save(GripperProfile p)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 电爪设置（耦合设置 → 电爪设置）");
        sb.AppendLine("; 时序对应原工程 DZReset/DZOpen/DZClose：使能复位 + 脉冲运行 + 等到位/报警");
        sb.AppendLine("; 输出/输入都填「IO 设置」里的功能名；输入留空表示不检查该信号");
        sb.AppendLine("; 长度单位 ms");
        sb.AppendLine();
        sb.AppendLine("[电爪]");
        sb.AppendLine($"名称={p.Name}");
        sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
        sb.AppendLine($"备注={p.Note}");
        sb.AppendLine($"步1输出={p.OutStep1}");
        sb.AppendLine($"步2输出={p.OutStep2}");
        sb.AppendLine($"回零输出={p.OutHome}");
        sb.AppendLine($"运行输出={p.OutRun}");
        sb.AppendLine($"复位输出={p.OutReset}");
        sb.AppendLine($"使能输出={p.OutEnable}");
        sb.AppendLine($"运行输入={p.InRun}");
        sb.AppendLine($"到位输入={p.InDone}");
        sb.AppendLine($"报警输入={p.InAlarm}");
        sb.AppendLine($"复位输入={p.InReset}");
        sb.AppendLine($"使能输入={p.InEnable}");
        sb.AppendLine($"夹持步位={p.ClampCodeText}");
        sb.AppendLine($"松开步位={p.OpenCodeText}");
        sb.AppendLine($"启动超时={p.StartTimeoutMs}");
        sb.AppendLine($"使能等待={p.EnableWaitMs}");
        sb.AppendLine($"复位脉冲={p.ResetPulseMs}");
        sb.AppendLine($"运行间隔={p.RunGapMs}");
        sb.AppendLine($"运行脉冲={p.RunPulseMs}");
        sb.AppendLine($"到位超时={p.MoveTimeoutMs}");
        sb.AppendLine($"回零超时={p.HomeTimeoutMs}");
        sb.AppendLine($"动作后等待={p.SettleMs}");
        sb.AppendLine($"无到位等待={p.NoDoneWaitMs}");
        sb.AppendLine($"报警中止={(p.AbortOnAlarm ? "是" : "否")}");
        sb.AppendLine($"报警宽限={p.AlarmGraceMs}");
        sb.AppendLine($"报警确认次数={p.AlarmConfirmCount}");
        sb.AppendLine($"忽略报警输入={(p.IgnoreAlarm ? "是" : "否")}");
        sb.AppendLine($"要求到位={(p.RequireDone ? "是" : "否")}");
        sb.AppendLine($"要求使能反馈={(p.RequireEnableFeedback ? "是" : "否")}");

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(GripperProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "步1输出": p.OutStep1 = value; break;
            case "步2输出": p.OutStep2 = value; break;
            case "回零输出": p.OutHome = value; break;
            case "运行输出": p.OutRun = value; break;
            case "复位输出": p.OutReset = value; break;
            case "使能输出": p.OutEnable = value; break;
            case "运行输入": p.InRun = value; break;
            case "到位输入": p.InDone = value; break;
            case "报警输入": p.InAlarm = value; break;
            case "复位输入": p.InReset = value; break;
            case "使能输入": p.InEnable = value; break;
            case "夹持步位": p.ClampCode = GripperProfile.ParseCode(value); break;
            case "松开步位": p.ReleaseCode = GripperProfile.ParseCode(value); break;
            case "启动超时": if (int.TryParse(value, out var v11)) p.StartTimeoutMs = v11; break;
            // 老配置兼容
            case "夹持用步2": if (value is "是" or "true" or "True" or "1") { p.ClampCode = 2; p.ReleaseCode = 1; } break;
            case "使能等待": if (int.TryParse(value, out var v1)) p.EnableWaitMs = v1; break;
            case "复位脉冲": if (int.TryParse(value, out var v2)) p.ResetPulseMs = v2; break;
            case "运行间隔": if (int.TryParse(value, out var v3)) p.RunGapMs = v3; break;
            case "运行脉冲": if (int.TryParse(value, out var v4)) p.RunPulseMs = v4; break;
            case "到位超时": if (int.TryParse(value, out var v5)) p.MoveTimeoutMs = v5; break;
            case "回零超时": if (int.TryParse(value, out var v6)) p.HomeTimeoutMs = v6; break;
            case "动作后等待": if (int.TryParse(value, out var v7)) p.SettleMs = v7; break;
            case "无到位等待": if (int.TryParse(value, out var v8)) p.NoDoneWaitMs = v8; break;
            case "报警中止": p.AbortOnAlarm = value is "是" or "true" or "True" or "1"; break;
            case "报警宽限": if (int.TryParse(value, out var v9)) p.AlarmGraceMs = v9; break;
            case "报警确认次数": if (int.TryParse(value, out var v10)) p.AlarmConfirmCount = v10; break;
            case "忽略报警输入": p.IgnoreAlarm = value is "是" or "true" or "True" or "1"; break;
            case "要求到位": p.RequireDone = value is "是" or "true" or "True" or "1"; break;
            case "要求使能反馈": p.RequireEnableFeedback = value is "是" or "true" or "True" or "1"; break;
        }
    }
}

/// <summary>Gripper.ini 的进程内缓存（界面和流程共用）。</summary>
public static class GripperHub
{
    private static readonly object Gate = new();
    private static readonly GripperStore Store = new();
    private static GripperProfile _profile = Store.Load();

    public static string ConfigPath => Store.Path;

    public static GripperProfile Profile
    {
        get
        {
            lock (Gate)
                return _profile.Clone();
        }
    }

    public static void Update(GripperProfile profile)
    {
        lock (Gate)
        {
            var copy = profile.Clone();
            Store.Save(copy);
            _profile = copy;
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _profile = Store.Load();
    }
}

/// <summary>电爪日志（Logs\Gripper.log，2MB 轮转）。</summary>
public static class GripperLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("Gripper");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "Gripper.log");

    public static void Write(string message) => Log.Info(message);
}
