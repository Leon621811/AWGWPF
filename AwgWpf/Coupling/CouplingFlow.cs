namespace AwgWpf.Coupling;

/// <summary>流程里一步能做的动作。新增动作只要在这里加一项 + 在 Runner 里实现即可。</summary>
public enum FlowActionKind
{
    /// <summary>按「耦合位置设置」里的位置移动（含该位置的步序）。参数1=位置名。</summary>
    MoveToPosition = 0,

    /// <summary>单轴绝对定位。参数1=轴名，参数2=目标值（μm/度）。</summary>
    AxisMoveTo = 1,

    /// <summary>单轴相对点动。参数1=轴名，参数2=距离（正负=方向）。</summary>
    AxisJog = 2,

    /// <summary>延时。参数1=秒。</summary>
    Delay = 3,

    /// <summary>IO 输出通/断。参数1=IO 功能名，参数2=通/断（开输出前会过逻辑限位）。</summary>
    IoOutput = 4,

    /// <summary>UV 机。参数1=点亮/熄灭/计时点亮，参数2=秒（仅计时点亮用）。</summary>
    Uv = 5,

    /// <summary>光开关切换通道。参数1=通道号。</summary>
    OpticalSwitch = 6,

    /// <summary>单轴回零。参数1=轴名。</summary>
    Home = 7,

    /// <summary>弹提示，操作员确认后继续。参数1=提示文字。</summary>
    Prompt = 8,

    /// <summary>
    /// 压力闭环压胶：按压力传感器读数逼近目标压力 → 保压 → 收尾。
    /// 参数1=压胶方案名；参数2=目标压力（可空，临时覆盖方案值）；参数3=保压秒（可空）。
    /// </summary>
    PressureLoop = 9,

    /// <summary>
    /// 等传感器条件成立：参数1=传感器名，参数2=条件（如 &gt;=10 / &lt;5 / 10±0.5），参数3=超时秒。
    /// </summary>
    WaitSensor = 10,

    /// <summary>
    /// 调平行（压力法）：θ 轴扫描 + 每个角度压到目标力记录 Z，拟合抛物线取顶点。
    /// 参数1=压合方案名（提供压力传感器/Z轴/目标力/速度/力上限）、参数2=θ轴名、参数3=扫描半角(度)。
    /// </summary>
    ParallelAlign = 11,

    /// <summary>
    /// 找最小光斑：沿扫描轴（一般 Z）扫一段，每点读光斑仪，宽度最小处 = 焦点。
    /// 参数1=「找最小光斑设置」里的方案名；参数2/3 留空。
    /// </summary>
    BeamSpot = 12,

    /// <summary>
    /// 电爪：IO 驱动的 2 位式电爪。参数1=动作（夹持 / 松开 / 使能复位 / 回零）。
    /// IO 功能名与时序在「耦合设置 → 电爪设置」里配。
    /// </summary>
    Gripper = 13,

    /// <summary>光角度/发散角计算（光角度页的方案，可只测首/尾通道）。</summary>
    OpticalAngle = 14,

    /// <summary>多通道找最小光斑（首/尾/首尾 × 输入/输出/双端，可 θZ 对齐）。</summary>
    /// <summary>多通道找最小光斑（首/尾/首尾 × 输入/输出/双端，可 θZ 对齐）。</summary>
    BeamSpotFind = 15,

    /// <summary>自动耦合（功率爬山）：逐轴找功率峰、回最佳，整轮收敛。</summary>
    AutoCouple = 16,

    /// <summary>XY 两轴分别找最小光斑：全程记录最小值、贴边扩展，默认停在最优点。</summary>
    BeamSpotXy = 17
}

/// <summary>动作的显示名与参数含义（界面/日志/ini 共用）。</summary>
public sealed record FlowActionInfo(
    FlowActionKind Kind,
    string Name,
    string Param1Label,
    string Param2Label,
    string Param3Label,
    string Hint);

public static class FlowActions
{
    public static IReadOnlyList<FlowActionInfo> All { get; } = new[]
    {
        new FlowActionInfo(FlowActionKind.MoveToPosition, "移动到位置", "位置名", "", "",
            "参数1 = 耦合位置设置里的位置名（该位置的轴按自己的步序移动）"),
        new FlowActionInfo(FlowActionKind.AxisMoveTo, "轴定位", "轴名", "目标值", "",
            "参数1 = 轴名（如 输入X），参数2 = 目标坐标（μm / 度）"),
        new FlowActionInfo(FlowActionKind.AxisJog, "轴点动", "轴名", "距离", "",
            "参数1 = 轴名，参数2 = 相对距离（正负表示方向）"),
        new FlowActionInfo(FlowActionKind.Delay, "延时", "秒", "", "",
            "参数1 = 等待秒数（可写 0.5）"),
        new FlowActionInfo(FlowActionKind.IoOutput, "IO 输出", "功能名", "通/断", "",
            "参数1 = IO 设置里的输出功能名，参数2 = 通(开) / 断(关)；打开前会检查逻辑限位"),
        new FlowActionInfo(FlowActionKind.Uv, "UV 机", "点亮/熄灭/计时", "秒", "",
            "参数1 = 点亮 / 熄灭 / 计时点亮，参数2 = 计时秒数（仅计时点亮用）"),
        new FlowActionInfo(FlowActionKind.OpticalSwitch, "光开关", "通道", "", "",
            "参数1 = 光开关通道号（1~4）"),
        new FlowActionInfo(FlowActionKind.Home, "回零", "轴名", "", "",
            "参数1 = 轴名，按该轴 Motor.ini 里的回零方式执行"),
        new FlowActionInfo(FlowActionKind.Prompt, "提示确认", "提示文字", "", "",
            "参数1 = 提示文字，弹框后点「确定」继续、「取消」终止流程"),
        new FlowActionInfo(FlowActionKind.PressureLoop, "闭环压合", "方案名", "目标压力/间隙覆盖", "保压秒(可空)",
            "参数1 = 「压合方案设置」里的方案名（控制方式=压力/间隙/触零退距，轴/传感器/速度/允差/保护都在方案里）；" +
            "参数2 = 临时覆盖目标值（压力闭环=目标压力；间隙闭环/触零退距=目标间隙/退回距离；留空用方案值）；" +
            "参数3 = 临时覆盖保压秒数（留空用方案值）"),
        new FlowActionInfo(FlowActionKind.ParallelAlign, "调平行（压力法）", "调平方案名", "θ轴(可空)", "半角(可空)",
            "参数1 = 「调平方案设置」里的方案名（压力传感器/压轴/θ轴1/θ轴2/轮数/目标力/力上限/扫描范围都在方案里）；" +
            "参数2 = 只调这一根 θ 轴（留空=按方案里配的轴交替调）；参数3 = 临时覆盖扫描半角（留空用方案值）。" +
            "原理：恒力下“Z 压入深度最小”= 两面最平行（刚度最大），比看力峰值准得多"),
        new FlowActionInfo(FlowActionKind.BeamSpot, "找最小光斑", "方案名", "", "",
            "参数1 = 「找最小光斑设置」里的方案名（扫描轴/范围/步距/速度/判据都在方案里）。" +
            "原理：沿扫描轴走一段读光斑仪，光斑宽度最小处 = 焦点 = 光斑最小；粗扫找谷再细扫细化"),
        new FlowActionInfo(FlowActionKind.BeamSpotFind, "多通道找最小光斑", "方案名", "", "",
            "按「多通道找最小光斑」方案扫输入/输出 XY，居中、存耦合位置，首尾用 θZ 对齐"),
        new FlowActionInfo(FlowActionKind.BeamSpotXy, "XY轴找最小光斑", "方案名", "", "",
            "按「XY轴找最小光斑」方案分别扫描 X/Y 轴，记录全程最小并回最佳点；比原工程单轴阈值早停更完整"),
        new FlowActionInfo(FlowActionKind.OpticalAngle, "光角度计算", "方案名", "范围(首尾/首/尾，可空)", "允许角度差覆盖(可空)",
            "用光角度/发散角设置里的方案：测首尾通道的角度/发散角，超差可中止"),
        new FlowActionInfo(FlowActionKind.AutoCouple, "自动耦合（爬山）", "方案名", "最大轮数(可空)", "",
            "按「自动耦合（功率爬山）」方案逐轴找功率峰（粗扫+三点抛物线收缩步长），可覆盖最大轮数；" +
            "对应原工程的「爬山」流程，但点数少、精度高，并保留二次爬山/突变剔除"),
        new FlowActionInfo(FlowActionKind.Gripper, "电爪", "动作", "", "",
            "参数1 = 夹持 / 松开 / 使能复位 / 回零；IO 功能名与时序在「耦合设置 → 电爪设置」里配。" +
            "夹持/松开：先选步位 → 脉冲「运行」→ 等「到位」（有超时，报警立即失败）"),
        new FlowActionInfo(FlowActionKind.WaitSensor, "等传感器条件", "传感器名", "条件", "超时秒",
            "参数1 = 传感器设置里的名称；参数2 = 条件，如 >=10 / <=5 / 10±0.5（压力/真空/温度都行）；" +
            "参数3 = 超时秒数（到时仍不满足就判失败，0/留空 = 300 秒）")
    };

    /// 按枚举取对应的信息条目。
    public static FlowActionInfo Get(FlowActionKind kind)
        => All.First(a => a.Kind == kind);

    /// <summary>旧版本动作名的兼容别名（老 ini 仍然能读入）。</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["压力闭环压胶"] = "闭环压合"
    };

    /// 按名称查找信息条目，找不到返回 null。
    public static FlowActionInfo? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var text = name.Trim();
        if (Aliases.TryGetValue(text, out var target))
            text = target;

        return All.FirstOrDefault(a => string.Equals(a.Name, text, StringComparison.OrdinalIgnoreCase));
    }

    /// 取所有方案名称列表。
    public static IReadOnlyList<string> Names() => All.Select(a => a.Name).ToArray();
}

/// <summary>流程里的一步：动作 + 最多三个参数。</summary>
public sealed class CouplingFlowStep
{
    /// 类型。
    public FlowActionKind Kind { get; set; } = FlowActionKind.MoveToPosition;

    /// 参数 1（含义随动作类型而定）。
    public string Param1 { get; set; } = "";

    /// 参数 2（含义随动作类型而定）。
    public string Param2 { get; set; } = "";

    /// 参数 3（含义随动作类型而定）。
    public string Param3 { get; set; } = "";

    public FlowActionInfo Info => FlowActions.Get(Kind);

    public string ActionText => Info.Name;

    public string GetParam(int index) => index switch
    {
        1 => Param1,
        2 => Param2,
        _ => Param3
    };

    public void SetParam(int index, string value)
    {
        switch (index)
        {
            case 1:
                Param1 = value ?? "";
                break;
            case 2:
                Param2 = value ?? "";
                break;
            default:
                Param3 = value ?? "";
                break;
        }
    }

    /// <summary>“移动到位置：装料位置” 这样的可读描述。</summary>
    public string Describe()
    {
        var parts = new[] { Param1, Param2, Param3 }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? Info.Name : $"{Info.Name}：{string.Join(" / ", parts)}";
    }

    /// 深拷贝。
    public CouplingFlowStep Clone() => new()
    {
        Kind = Kind,
        Param1 = Param1,
        Param2 = Param2,
        Param3 = Param3
    };

    /// <summary>序列化成 ini 里的一行：动作名|参数1|参数2|参数3（空参数留空）。</summary>
    public string ToIniText()
        => string.Join("|", new[] { Info.Name, Param1 ?? "", Param2 ?? "", Param3 ?? "" }).TrimEnd('|');

    public static bool TryParse(string? text, out CouplingFlowStep step, out string error)
    {
        step = new CouplingFlowStep();
        error = "";

        var parts = (text ?? "").Split('|');
        if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
        {
            error = "步骤内容为空";
            return false;
        }

        var info = FlowActions.FindByName(parts[0]);
        if (info is null)
        {
            error = $"未知动作「{parts[0].Trim()}」";
            return false;
        }

        step.Kind = info.Kind;
        step.Param1 = parts.Length > 1 ? parts[1].Trim() : "";
        step.Param2 = parts.Length > 2 ? parts[2].Trim() : "";
        step.Param3 = parts.Length > 3 ? parts[3].Trim() : "";
        return true;
    }
}

/// <summary>一个耦合流程：名称 + 启用 + 备注 + 有序步骤。</summary>
public sealed class CouplingFlow
{
    /// 名称。
    public string Name { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注。
    public string Note { get; set; } = "";

    public List<CouplingFlowStep> Steps { get; } = new();

    /// 是否为空（无任何轴目标）。
    public bool IsEmpty => Steps.Count == 0;

    /// 深拷贝。
    public CouplingFlow Clone()
    {
        var clone = new CouplingFlow { Name = Name, Enabled = Enabled, Note = Note };
        foreach (var step in Steps)
            clone.Steps.Add(step.Clone());
        return clone;
    }

    public static CouplingFlow CreateDefault(int index)
        => new() { Name = $"流程{Math.Max(1, index)}", Enabled = true };

    /// 生成可读的描述文本。
    public string Describe()
        => IsEmpty
            ? "（还没有步骤）"
            : string.Join(" → ", Steps.Select((s, i) => $"{i + 1}.{s.Describe()}"));
}

/// <summary>CouplingFlows.ini 读写（一个 [流程N] 段 = 一个流程，步骤N=动作|参数…）。</summary>
public sealed class CouplingFlowStore
{
    private static readonly System.Text.Encoding FileEncoding =
        new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private const string StepPrefix = "步骤";

    public CouplingFlowStore(string? path = null) => Path = path ?? DefaultPath;

    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("CouplingFlows.ini");

    public List<CouplingFlow> Load()
    {
        var list = new List<CouplingFlow>();
        if (!System.IO.File.Exists(Path))
            return list;

        string[] lines;
        try
        {
            lines = System.IO.File.ReadAllLines(Path, System.Text.Encoding.UTF8);
        }
        catch
        {
            return list;
        }

        CouplingFlow? current = null;
        var steps = new SortedDictionary<int, string>();

        void Flush()
        {
            if (current is null)
                return;

            foreach (var pair in steps)
            {
                if (CouplingFlowStep.TryParse(pair.Value, out var step, out _))
                    current.Steps.Add(step);
            }

            steps.Clear();
            list.Add(current);
            current = null;
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                current = new CouplingFlow();
                continue;
            }

            var index = line.IndexOf('=');
            if (current is null || index <= 0)
                continue;

            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();

            if (key.StartsWith(StepPrefix, StringComparison.Ordinal)
                && int.TryParse(key[StepPrefix.Length..].Trim(), out var order))
            {
                steps[order] = value;
                continue;
            }

            switch (key)
            {
                case "名称":
                    current.Name = value;
                    break;
                case "启用":
                    current.Enabled = value is "是" or "true" or "True" or "1";
                    break;
                case "备注":
                    current.Note = value;
                    break;
            }
        }

        Flush();
        list.RemoveAll(f => string.IsNullOrWhiteSpace(f.Name) && f.Steps.Count == 0);
        return list;
    }

    public void Save(IEnumerable<CouplingFlow> flows)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 耦合流程设置（耦合设置 → 耦合流程设置）");
        sb.AppendLine("; 一个 [流程N] 段 = 一个流程；步骤N=动作|参数1|参数2|参数3，按 N 从小到大执行");
        foreach (var action in FlowActions.All)
            sb.AppendLine($";   {action.Name}：{action.Hint}");
        sb.AppendLine();

        var index = 0;
        foreach (var flow in flows)
        {
            index++;
            sb.AppendLine($"[流程{index}]");
            sb.AppendLine($"名称={flow.Name}");
            sb.AppendLine($"启用={(flow.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={flow.Note}");
            for (var i = 0; i < flow.Steps.Count; i++)
                sb.AppendLine($"{StepPrefix}{i + 1}={flow.Steps[i].ToIniText()}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            System.IO.Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }
}

/// <summary>耦合流程全局持有者（设置窗口、以后「开始」按钮共用）。</summary>
public static class CouplingFlowHub
{
    private static readonly object Gate = new();
    private static readonly CouplingFlowStore Store = new();
    private static IReadOnlyList<CouplingFlow> _flows = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<CouplingFlow> Flows
    {
        get
        {
            lock (Gate)
                return _flows;
        }
    }

    public static CouplingFlow? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Flows.FirstOrDefault(f =>
                string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<CouplingFlow> flows)
    {
        lock (Gate)
        {
            var list = flows.Select(f => f.Clone()).ToList();
            Store.Save(list);
            _flows = list;
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _flows = Load();
    }

    private static IReadOnlyList<CouplingFlow> Load()
    {
        try
        {
            return new CouplingFlowStore().Load();
        }
        catch
        {
            return Array.Empty<CouplingFlow>();
        }
    }
}
