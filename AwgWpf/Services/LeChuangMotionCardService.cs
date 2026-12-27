using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AwgWpf.Services;

/// <summary>
/// 乐创（LtMc）运动控制卡服务，封装厂商库 LtMcLv1P1.dll。
/// 初始化流程与原工程 MPC2810.SetBoard() 保持一致：
///   get_lib_ver() → auto_set() → init_board() → keep_card_status(1)
/// </summary>
public sealed class LeChuangMotionCardService : IMotionCardService
{
    private const string DllName = "LtMcLv1P1.dll";
    // 初始化超时上限：厂商 DLL 的 auto_set/init_board 可能阻塞（如卡未插好），
    // 超时后放弃等待并把后台任务隔离，避免 UI 永久卡死。
    private const int InitTimeoutSeconds = 15;
    private readonly object _initializationGate = new();
    private bool _initializationInProgress;
    private bool _shutdownRequested;
    private CancellationTokenSource? _activeInitializationCts;

    /// <summary>设备显示名。</summary>
    public string DisplayName => "乐创运动控制卡";

    /// <summary>板卡是否已初始化成功、可驱动轴运动。</summary>
    public bool IsReady { get; private set; }

    /// <summary>最近一次初始化结果（型号/轴数/错误码/过程日志）。</summary>
    public MotionCardInitResult? Result { get; private set; }

    /// <summary>
    /// 异步初始化板卡：在后台线程跑 <see cref="InitializeCore"/>，UI 线程最多等 15 秒。
    /// <para>超时/取消时会取消后台令牌并调用 <see cref="ObserveFault"/> 吞掉后台异常，
    /// 防止未观察到的 Task 异常；DLL 加载失败类异常会给出 native 库位宽提示。</para>
    /// </summary>
    /// <param name="cancellationToken">外部取消令牌。</param>
    /// <returns>初始化结果（成功或带错误说明的失败结果）。</returns>
    public async Task<MotionCardInitResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        var log = new List<string>();
        void Add(string message) => log.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        using var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        initCts.CancelAfter(TimeSpan.FromSeconds(InitTimeoutSeconds));

        lock (_initializationGate)
        {
            if (_shutdownRequested)
            {
                Add("拒绝初始化：运动卡服务已进入退出释放流程。");
                return Fail(log, "运动卡服务正在关闭", simulated: false);
            }

            if (IsReady && Result is not null)
                return Result;

            if (_initializationInProgress)
            {
                Add("拒绝重复初始化：上一轮调用仍在运动卡厂商驱动中执行，尚未返回。请等待后重试。");
                return Fail(log, "上一轮运动卡初始化仍在执行，当前不能重试", simulated: false);
            }

            _initializationInProgress = true;
            _activeInitializationCts = initCts;
        }

        Add($"正在加载驱动库 {DllName} …");

        MotionCardInitResult result;
        Task<MotionCardInitResult>? work = null;
        try
        {
            work = Task.Run(() => InitializeCore(log, Add, initCts.Token), CancellationToken.None);
            _ = work.ContinueWith(
                _ =>
                {
                    bool releaseAfterInitialization;
                    lock (_initializationGate)
                    {
                        _initializationInProgress = false;
                        if (ReferenceEquals(_activeInitializationCts, initCts))
                            _activeInitializationCts = null;
                        releaseAfterInitialization = _shutdownRequested;
                        if (releaseAfterInitialization)
                            IsReady = false;
                    }

                    if (releaseAfterInitialization)
                    {
                        try
                        {
                            Motion.NativeCardGate.RunSync(() => LtMc.exit_set(), timeoutMs: 5000);
                        }
                        catch
                        {
                            // 退出期间的迟到初始化清理是 best effort。
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            var finished = await Task.WhenAny(
                work,
                Task.Delay(Timeout.InfiniteTimeSpan, initCts.Token)).ConfigureAwait(true);

            if (finished != work)
            {
                initCts.Cancel();
                ObserveFault(work);
                cancellationToken.ThrowIfCancellationRequested();
                Add($"初始化超时（{InitTimeoutSeconds} 秒），请检查运动控制卡与驱动是否正常。");
                result = Fail(log, "初始化超时", simulated: false);
            }
            else
            {
                result = await work.ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            initCts.Cancel();
            if (work is not null)
                ObserveFault(work);
            throw;
        }
        catch (Exception ex)
        {
            if (work is null)
            {
                lock (_initializationGate)
                    _initializationInProgress = false;
            }
            Add($"初始化异常：{ex.GetType().Name} - {ex.Message}");

            if (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                var arch = Environment.Is64BitProcess ? "x64" : "x86";
                Add($"提示：请确认 native\\{arch}\\ 下的 LtMc 原生库已随程序复制到输出目录，且位宽与进程一致。");
            }

            var (errCode, errText) = ReadLastError(Add);
            result = new MotionCardInitResult
            {
                Success = false,
                Simulated = true,
                ErrorCode = errCode,
                ErrorText = errText,
                Message = string.IsNullOrEmpty(errText) ? ex.Message : errText,
                Log = log.ToArray()
            };
        }

        Result = result;
        IsReady = result.Success;
        return result;
    }

    /// <summary>
    /// 观察并吞掉已取消后台任务的异常，避免 UnobservedTaskException。
    /// 仅在任务 Faulted 时同步读取 its Exception，不改变任务结果。
    /// </summary>
    private static void ObserveFault(Task task)
    {
        _ = task.ContinueWith(
            completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// 关闭板卡：先同步停掉全部轴（急停）再 exit_set()，失败不影响退出流程。
    /// 未初始化成功时不调用厂商库（避免 DLL 未加载时抛异常）。
    /// </summary>
    public Task ShutdownAsync()
    {
        CancellationTokenSource? activeInitialization;
        lock (_initializationGate)
        {
            _shutdownRequested = true;
            if (_initializationInProgress)
            {
                activeInitialization = _activeInitializationCts;
            }
            else
            {
                activeInitialization = null;
            }
        }

        if (activeInitialization is not null)
        {
            try
            {
                activeInitialization.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 初始化等待已结束，后台驱动调用仍可能在返回途中。
            }
            return Task.CompletedTask;
        }

        if (!IsReady)
            return Task.CompletedTask;

        try
        {
            var stop = Motion.MotionStopCoordinator.StopAllBlocking(emergency: true);
            if (!stop.Success)
                AwgWpf.Infrastructure.Logging.Log.For("MotorSafety").Error(stop.Message);

            // 停轴入口刻意绕过普通调用门闩；释放库句柄则必须等待所有已进入的
            // 位置/IO/运动调用退出，避免 exit_set 与仍在执行的原生调用并发。
            Motion.NativeCardGate.RunSync(() => LtMc.exit_set(), timeoutMs: 5000);
        }
        catch
        {
            // 忽略卸载异常
        }

        IsReady = false;
        return Task.CompletedTask;
    }

    /// <summary>
    /// 真正的初始化流程（在后台线程执行，可能被取消）：
    /// reset_err → get_lib_ver → auto_set → init_board → keep_card_status →
    /// 读取板卡数/轴数/型号 → 逐卡加载配置 ini → 配置输出模式/限位/原点/报警。
    /// 每一步的结果都写入 <paramref name="log"/> 供界面展示与现场排查。
    /// </summary>
    /// <param name="log">过程日志累积列表。</param>
    /// <param name="add">带时间戳追加一行日志的委托。</param>
    /// <param name="cancellationToken">取消令牌，每步前检查。</param>
    private static MotionCardInitResult InitializeCore(
        List<string> log, Action<string> add, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // 0. 清空历史错误记录，避免读到上一次运行遗留的错误码
        try
        {
            var rcReset = LtMc.reset_err();
            add($"reset_err() 返回 {rcReset}（清空历史错误记录）");
        }
        catch (Exception ex)
        {
            add($"reset_err() 调用失败：{ex.GetType().Name}");
        }

        // 1. 读取驱动库版本（未初始化时可能返回 -1，不影响流程）
        var libVersion = string.Empty;
        try
        {
            var rc = LtMc.get_lib_ver(out var major, out var minor1, out var minor2);
            add($"get_lib_ver() 返回 {rc}");
            if (rc >= 0)
            {
                libVersion = $"{major}.{minor1}.{minor2}";
                add($"驱动库版本：{libVersion}");
            }
            else
            {
                add("驱动库版本暂不可用（板卡初始化后再尝试读取）。");
            }
        }
        catch (Exception ex)
        {
            add($"读取驱动库版本失败：{ex.GetType().Name}");
        }

        // 2. 自动检测板卡（对应原工程 auto_set）
        cancellationToken.ThrowIfCancellationRequested();
        add("调用 auto_set() 自动检测板卡 …");
        var sw = Stopwatch.StartNew();
        var axes = LtMc.auto_set();
        sw.Stop();
        add($"auto_set() 返回 {axes}，耗时 {sw.ElapsedMilliseconds} ms");

        if (axes <= 0)
        {
            add("未检测到运动控制卡（auto_set 返回值 ≤ 0）。");
            var (errCode, errText) = ReadLastError(add);

            // --force-sim：无卡时也把「init_board 之后」的链路跑一遍（只校验配置，不调 DLL）
            if (IsForceSimulation)
            {
                add("【--force-sim】无卡模拟：校验卡配置文件路径/编码，并跳过后续原生调用。");
                for (var i = 1; i <= 4; i++)
                {
                    var p = ResolveCardConfigPath(i);
                    if (p is null)
                    {
                        add($"  卡 {i}：未找到 1400_{i - 1}.ini（会跳过 load_configfile）");
                        continue;
                    }

                    var size = new System.IO.FileInfo(p).Length;
                    var pathBytes = CardConfigEncoding.GetBytes(p + "\0");
                    add($"  卡 {i}：{p}");
                    add($"         {size} 字节，ANSI 路径字节数 {pathBytes.Length}");
                }

                return new MotionCardInitResult
                {
                    Success = true,
                    Simulated = true,
                    BoardCount = 4,
                    AxisCount = 16,
                    LibraryVersion = libVersion,
                    ErrorCode = errCode,
                    ErrorText = errText,
                    Message = "无卡模拟模式（--force-sim）",
                    Log = log.ToArray()
                };
            }

            return new MotionCardInitResult
            {
                Success = false,
                Simulated = true,
                BoardCount = 0,
                AxisCount = 0,
                LibraryVersion = libVersion,
                ErrorCode = errCode,
                ErrorText = errText,
                Message = string.IsNullOrEmpty(errText) ? "未检测到乐创运动控制卡" : errText,
                Log = log.ToArray()
            };
        }

        // 3. 初始化板卡（对应原工程 init_board）
        cancellationToken.ThrowIfCancellationRequested();
        add("调用 init_board() 初始化板卡 …");
        var boards = LtMc.init_board();
        add($"init_board() 返回 {boards}");

        if (boards <= 0)
        {
            add("板卡初始化失败（init_board 返回值 ≤ 0）。");
            var (errCode, errText) = ReadLastError(add);
            return new MotionCardInitResult
            {
                Success = false,
                Simulated = false,
                BoardCount = 0,
                AxisCount = axes,
                LibraryVersion = libVersion,
                ErrorCode = errCode,
                ErrorText = errText,
                Message = string.IsNullOrEmpty(errText) ? "板卡初始化失败" : errText,
                Log = log.ToArray()
            };
        }

        // 4. 逐卡加载硬件配置文件（原工程是 load_configfile(i, @"D:\1400_i.ini")；
        //    本程序优先程序目录 Configuration\1400_{i}.ini，找不到才回退原路径）
        //    文件格式即乐创官方 Demo 生成：[卡类型] CardType=MPC1400 / [轴1..4] 限位原点报警等 / [通用输入] 12 路
        for (var i = 1; i <= boards; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = ResolveCardConfigPath(i);
            if (path is null)
            {
                add($"未找到卡 {i} 的硬件配置文件（Data\\Configuration\\1400_{i}.ini、旧版 Configuration\\1400_{i}.ini 或 D:\\1400_{i}.ini），跳过 load_configfile");
                continue;
            }

            add($"卡 {i} 硬件配置：{path}");
            var limitLogic = DescribeLimitLogic(path);
            if (limitLogic.Length > 0)
                add($"卡 {i} 限位输入配置：{limitLogic}（ElLogic 0=低电平有效 1=高电平有效）");

            try
            {
                // ⚠ 关键修复：第二个参数是「配置文件路径」的 ANSI 字节（头文件 const char* FileName），
                //   不是文件内容！之前误传了文件内容，厂商库会把内容当路径解析 → 原生层崩溃（闪退无提示）。
                var pathBytes = CardConfigEncoding.GetBytes(path + "\0");
                var rc = LtMc.load_configfile(i, pathBytes);
                add($"load_configfile(卡 {i}) 返回 {rc}（{path}）");

                if (rc != 0)
                    add($"⚠ 卡 {i} 配置未加载成功，仍使用控制卡默认配置（默认 EL 低电平有效），限位状态可能不符合现场接线");
            }
            catch (Exception ex)
            {
                add($"load_configfile(卡 {i}) 异常：{ex.GetType().Name} - {ex.Message}");
            }
        }

        // 5. 保持板卡状态（对应原工程 keep_card_status(i, 1)）
        for (var i = 1; i <= boards; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var rc = LtMc.keep_card_status(i, 1);
                add($"keep_card_status(卡 {i}, 1) 返回 {rc}");
            }
            catch (Exception ex)
            {
                add($"keep_card_status(卡 {i}) 异常：{ex.GetType().Name}");
            }
        }



        // 5. 读取库版本信息
        if (string.IsNullOrEmpty(libVersion))
        {
            try
            {
                var rc = LtMc.get_lib_ver(out var major, out var minor1, out var minor2);
                if (rc >= 0)
                    libVersion = $"{major}.{minor1}.{minor2}";
                add($"get_lib_ver() 复读返回 {rc}，版本 {libVersion}");
            }
            catch
            {
                // 忽略
            }
        }

        var maxAxes = 0;
        try
        {
            maxAxes = LtMc.get_max_axe();
            add($"get_max_axe() 返回 {maxAxes}");
        }
        catch (Exception ex)
        {
            add($"读取最大轴数失败：{ex.GetType().Name}");
        }

        // 6. 读取控制卡型号信息（卡型代码 + 固件版本）与每卡轴数
        var cardType = -1;
        var firmware = string.Empty;
        try
        {
            var rc = LtMc.get_card_ver(1, out var type, out var fwMajor, out var fwMinor1, out var fwMinor2);
            if (rc == 0)
            {
                cardType = type;
                firmware = $"{fwMajor}.{fwMinor1}.{fwMinor2}";
                add($"get_card_ver(卡 1) 返回 0，卡型代码 {type}，固件版本 {firmware}");
            }
            else
            {
                add($"get_card_ver(卡 1) 返回 {rc}，卡型/固件信息不可用");
            }
        }
        catch (Exception ex)
        {
            add($"读取卡型与固件版本失败：{ex.GetType().Name}");
        }

        var axesPerCard = 0;
        for (var i = 1; i <= boards; i++)
        {
            try
            {
                var ax = LtMc.get_axe(i);
                if (i == 1)
                    axesPerCard = ax;
                add($"get_axe(卡 {i}) 返回 {ax}（每卡轴数）");
            }
            catch (Exception ex)
            {
                add($"读取卡 {i} 轴数失败：{ex.GetType().Name}");
            }
        }

        var cardModel = DescribeModel(axesPerCard);
        if (!string.IsNullOrEmpty(cardModel))
            add($"控制卡型号：{cardModel}");

        add($"初始化完成：{boards} 张板卡，{(maxAxes > 0 ? maxAxes : axes)} 轴。");
        cancellationToken.ThrowIfCancellationRequested();

        return new MotionCardInitResult
        {
            Success = true,
            Simulated = false,
            BoardCount = boards,
            AxisCount = maxAxes > 0 ? maxAxes : axes,
            LibraryVersion = libVersion,
            CardModel = cardModel,
            CardType = cardType,
            FirmwareVersion = firmware,
            AxesPerCard = axesPerCard,
            Message = $"初始化成功：{boards} 张板卡",
            Log = log.ToArray()
        };
    }

    /// <summary>
    /// 读取控制卡错误码并翻译成中文说明。
    /// 优先用 get_last_err（手册：0-无错误，非 0 即错误码）；
    /// 若为 0 再顺带扫描 get_err(1..3) 最近几条记录。
    /// </summary>
    private static (uint Code, string Text) ReadLastError(Action<string> add)
    {
        try
        {
            var last = LtMc.get_last_err();
            if (last != 0)
            {
                var code = unchecked((uint)last);
                var text = MotionCardErrorCodes.Describe(code);
                add($"get_last_err() = 0x{code:X8} → {text}");
                return (code, text);
            }

            add("get_last_err() = 0（无错误记录）");
        }
        catch (Exception ex)
        {
            add($"get_last_err() 调用失败：{ex.GetType().Name}");
            return (0, string.Empty);
        }

        try
        {
            for (var i = 1; i <= 3; i++)
            {
                if (LtMc.get_err(i, out var data) != 0)
                    break;
                if (data == 0)
                    continue;

                var code = unchecked((uint)data);
                var text = MotionCardErrorCodes.Describe(code);
                add($"get_err({i}) = 0x{code:X8} → {text}");
                return (code, text);
            }
        }
        catch (Exception ex)
        {
            add($"get_err() 调用失败：{ex.GetType().Name}");
        }

        add("未能读取到控制卡错误码（get_last_err / get_err 均无有效记录）");
        return (0, string.Empty);
    }

    /// <summary>
    /// 查找第 card 张卡（API 卡号 1 基）的硬件配置文件。
    /// 优先级：程序目录 Configuration\1400_{card}.ini（随程序发布、现场修改的就是这份）
    ///        → 原工程 D:\1400_{card}.ini（兼容老机器）→ 旧工程 bin\Debug 副本。
    /// 文件名 1 基/0 基都试：1400_1.ini=第1张卡，也兼容 1400_0.ini=第1张卡。
    /// </summary>
    private static string? ResolveCardConfigPath(int card)
    {
        string[] names = { $"1400_{card}.ini", $"1400_{card - 1}.ini" };

        // 1) 程序目录（和 Motor.ini 一样：配置跟程序走）
        foreach (var name in names)
        {
            var local = AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath(name);
            if (System.IO.File.Exists(local))
                return local;
        }

        // 2) 原工程路径 D:\1400_{i}.ini，仅当程序目录没有对应文件时兜底
        foreach (var name in names)
        {
            var original = System.IO.Path.Combine(@"D:\", name);
            if (System.IO.File.Exists(original))
                return original;
        }

        // 3) 旧工程目录副本
        foreach (var name in names)
        {
            var legacy = System.IO.Path.Combine(@"D:\AWG耦合系统\bin\Debug", name);
            if (System.IO.File.Exists(legacy))
                return legacy;
        }

        return null;
    }

    /// <summary>
    /// 从卡配置里摘出限位输入相关配置（ElLogic / EnableEl），写进初始化日志。
    /// 现场出现“正负限位同时有效”时，先看这里判断是低电平有效还是高电平有效，
    /// 再对照限位开关是常开还是常闭。
    /// </summary>
    private static string DescribeLimitLogic(string path)
    {
        try
        {
            var parts = new List<string>();

            foreach (var raw in System.IO.File.ReadAllLines(path, CardConfigEncoding))
            {
                var line = raw.Trim();
                if (line.Length == 0 ||
                    line.StartsWith(";", StringComparison.Ordinal) ||
                    line.StartsWith("#", StringComparison.Ordinal))
                    continue;

                var eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;

                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (value.Length == 0)
                    continue;

                if (key.StartsWith("ElLogic", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("EnableEl", StringComparison.OrdinalIgnoreCase))
                    parts.Add($"{key}={value}");
            }

            return parts.Count == 0 ? "" : string.Join(", ", parts);
        }
        catch
        {
            return "";
        }
    }

    /// <summary>厂商库要求 ANSI(GBK) 编码的 C 字符串路径（不能用 UTF-8）。</summary>
    private static readonly System.Text.Encoding CardConfigEncoding = CreateCardConfigEncoding();

    private static System.Text.Encoding CreateCardConfigEncoding()
    {
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(936);
        }
        catch
        {
            return System.Text.Encoding.Default;
        }
    }

    /// <summary>命令行含 --force-sim 时启用无卡模拟，用于真机前验证 init 之后的全部链路。</summary>
    private static bool IsForceSimulation
        => Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--force-sim", StringComparison.OrdinalIgnoreCase));

    /// <summary>依据每卡轴数推断控制器型号（手册 5.4.1：P1 系列 4 轴/8 轴两类）。</summary>
    private static string DescribeModel(int axesPerCard)
        => axesPerCard switch
        {
            4 => "4 轴卡（MPC1400 / MPC3400）",
            8 => "8 轴卡（MPC1800 / MPC3800）",
            > 0 => $"{axesPerCard} 轴卡",
            _ => string.Empty
        };

    /// <summary>构造一个失败结果：轴数/板卡数归零，附带过程日志与失败原因。</summary>
    private static MotionCardInitResult Fail(List<string> log, string message, bool simulated)
        => new()
        {
            Success = false,
            Simulated = simulated,
            BoardCount = 0,
            AxisCount = 0,
            Message = message,
            Log = log.ToArray()
        };

    /// <summary>乐创运动控制卡厂商库 P/Invoke 声明（x86）。</summary>
    private static class LtMc
    {
        [DllImport(DllName, EntryPoint = "auto_set", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>自动检测在线轴，返回检测到的轴数（≤0 表示未检测到板卡）。对应原工程 auto_set()。</summary>
        public static extern int auto_set();

        [DllImport(DllName, EntryPoint = "init_board", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>按 auto_set 的结果初始化板卡，返回成功初始化的板卡数（≤0 为失败）。</summary>
        public static extern int init_board();

        [DllImport(DllName, EntryPoint = "keep_card_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置板卡状态维护标志。flag=1 开启后驱动持续维护板卡状态。</summary>
        public static extern int keep_card_status(int cardno, int flag);

        [DllImport(DllName, EntryPoint = "get_max_axe", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>返回系统允许的最大轴数。</summary>
        public static extern int get_max_axe();

        [DllImport(DllName, EntryPoint = "get_board_num", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>返回检测到的板卡数量。</summary>
        public static extern int get_board_num();

        [DllImport(DllName, EntryPoint = "get_axe", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>返回第 card 张卡（1 基）上的轴数。</summary>
        public static extern int get_axe(int card);

        [DllImport(DllName, EntryPoint = "get_card_ver", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>读第 card 张卡的固件版本：type 型号、major 主版本、minor1/minor2 次版本。</summary>
        public static extern int get_card_ver(int card, out int type, out int major, out int minor1, out int minor2);

        [DllImport(DllName, EntryPoint = "get_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>读取第 index 条历史错误记录到 data；配合 get_last_err 定位错误来源。</summary>
        public static extern int get_err(int index, out int data);

        [DllImport(DllName, EntryPoint = "load_configfile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>向第 card 张卡加载配置文件。fileName 须是 ANSI(GBK) 编码的以 \0 结尾路径字节。</summary>
        public static extern int load_configfile(int card, byte[] fileName);

        [DllImport(DllName, EntryPoint = "get_last_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>读最近一次错误码（0=无错误，非 0 为错误码），手册 14.4.3.1。</summary>
        public static extern int get_last_err();

        [DllImport(DllName, EntryPoint = "reset_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>清空板卡历史错误记录，初始化前调用避免读到旧错误码。</summary>
        public static extern int reset_err();

        [DllImport(DllName, EntryPoint = "get_lib_ver", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>读厂商动态库版本 major.minor1.minor2；未初始化时可能返回负值。</summary>
        public static extern int get_lib_ver(out int major, out int minor1, out int minor2);

        // ---- 与原工程 InitMPC08 一致的每轴 IO 逻辑设置（EL/ORG/ALM 极性、输出模式） ----
        [DllImport(DllName, EntryPoint = "set_outmode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置轴脉冲输出模式：mode 输出模式、logic 正/负逻辑极性。与原工程一致。</summary>
        public static extern int set_outmode(int axis, int mode, int logic);

        [DllImport(DllName, EntryPoint = "set_home_mode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置轴的回零（找原点）模式。</summary>
        public static extern int set_home_mode(int axis, int mode);

        [DllImport(DllName, EntryPoint = "enable_org", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>使能/禁用轴的原点（ORG）信号，flag=1 使能。</summary>
        public static extern int enable_org(int axis, int flag);

        [DllImport(DllName, EntryPoint = "enable_el", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>使能/禁用轴的限位（EL）信号，flag=1 使能。</summary>
        public static extern int enable_el(int axis, int flag);

        [DllImport(DllName, EntryPoint = "enable_alm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>使能/禁用轴的报警（ALM）信号，flag=1 使能。</summary>
        public static extern int enable_alm(int axis, int flag);

        [DllImport(DllName, EntryPoint = "set_el_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置限位信号的有效电平逻辑（常开/常闭），flag 见手册。</summary>
        public static extern int set_el_logic(int axis, int flag);

        [DllImport(DllName, EntryPoint = "set_org_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置原点信号的有效电平逻辑。</summary>
        public static extern int set_org_logic(int axis, int flag);

        [DllImport(DllName, EntryPoint = "set_alm_logic", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置报警信号的有效电平逻辑。</summary>
        public static extern int set_alm_logic(int axis, int flag);

        [DllImport(DllName, EntryPoint = "enable_axis_softlimit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>使能/禁用轴软件限位，flag=1 使能。</summary>
        public static extern int enable_axis_softlimit(int axis, int flag);

        [DllImport(DllName, EntryPoint = "set_backlash", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>设置轴的反向间隙补偿值（脉冲数）。</summary>
        public static extern int set_backlash(int axis, int backlash);

        [DllImport(DllName, EntryPoint = "sudden_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>立即急停指定轴（厂商急停调用）。软件急停有意绕过普通串行队列直接调它。</summary>
        public static extern int sudden_stop(int axis);

        [DllImport(DllName, EntryPoint = "exit_set", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        /// <summary>释放/关闭板卡，程序退出前调用。</summary>
        public static extern int exit_set();
    }
}
