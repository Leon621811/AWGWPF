using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AwgWpf.Services;

namespace AwgWpf;

/// <summary>
/// 应用入口：启动画面 → 运动控制卡初始化界面 → 主界面（或退出）。
/// </summary>
public partial class App : Application
{
    private LeChuangMotionCardService? _motionCard;

    public App()
    {
        // 全局异常兜底：任何未处理异常都落到 crash.log，避免"闪退无提示"
        DispatcherUnhandledException += (_, e) =>
        {
            WriteCrashLog("Dispatcher", e.Exception);
            MessageBox.Show(
                $"程序发生异常，已写入日志：\n{CrashLogPath}\n\n{e.Exception.GetType().Name}: {e.Exception.Message}",
                "程序异常", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("AppDomain", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("Task", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>崩溃日志路径（程序目录下 crash.log）。</summary>
    public static string CrashLogPath => Path.Combine(AppContext.BaseDirectory, "crash.log");

    private static void WriteCrashLog(string source, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] ====");
            sb.AppendLine($"进程位数：{(Environment.Is64BitProcess ? "x64" : "x86")}  OS：{Environment.OSVersion}");
            sb.AppendLine(ex?.ToString() ?? "(无异常对象)");
            sb.AppendLine();
            File.AppendAllText(CrashLogPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
            // 写日志失败时忽略，避免二次崩溃
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        AwgWpf.Infrastructure.Storage.AppPaths.EnsureConfigurationInitialized();

        // 现场排查用：把“这次跑的是哪个版本”写进日志
        try
        {
            Coupling.CouplingLog.Write(AwgWpf.AppInfo.Banner);
        }
        catch
        {
            // 日志失败不影响启动
        }
        base.OnStartup(e);

        this.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        _motionCard = new LeChuangMotionCardService();

        // 开发/调试用：直接打开马达设置窗口（如 AwgSystem.exe --motor）
        if (e.Args.Any(a => a.Equals("--motor", StringComparison.OrdinalIgnoreCase)))
        {
            var settings = new MotorSettingsWindow();
            this.MainWindow = settings;
            this.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
            settings.Show();
            return;
        }

        var splash = new SplashWindow();
        splash.Show();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            splash.Close();

            // 初始化界面：执行乐创运动控制卡初始化，由用户选择继续或退出
            var initWindow = new InitWindow(_motionCard);
            var goAhead = initWindow.ShowDialog() == true;
            if (!goAhead)
            {
                Shutdown();
                return;
            }

            // 硬件初始化完成后进行用户认证；认证失败/取消时不进入主界面。
            var login = new LoginWindow();
            var authenticated = login.ShowDialog() == true;
            if (!authenticated || AwgWpf.Authentication.AuthSessionManager.Current is null)
            {
                Shutdown();
                return;
            }

            var main = new MainWindow(_motionCard);
            this.MainWindow = main;
            this.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
            main.Show();
        };
        timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 先确保所有物理轴停止，再释放任何设备资源。
        if (Motion.MotionHub.CardReady || Motion.MotionHub.Ready)
        {
            try
            {
                Task.Run(() => Motion.MotionStopCoordinator.StopAllBlocking(emergency: true))
                    .Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // 退出流程中记录在安全日志；随后仍要继续释放设备。
            }
        }

        // 退出前关闭 BP209 会话，释放 USB/VISA 资源
        try
        {
            Task.Run(() => Beam.BeamProfilerHub.Service.Dispose())
                .Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 忽略退出时关闭 BP209 的异常
        }

        // 退出前关闭光开关串口
        try
        {
            Task.Run(() => OpticalSwitch.OpticalSwitchHub.Service.Dispose())
                .Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 忽略退出时关闭光开关的异常
        }

        // 退出前先熄灭 UV 再关闭串口，避免 UV 一直亮着
        try
        {
            Task.Run(() =>
            {
                var uv = Uv.UvMachineHub.Service;
                try
                {
                    if (uv.IsConnected && uv.IsOn)
                        uv.SetStateAsync(false).Wait(TimeSpan.FromSeconds(1));
                }
                catch
                {
                    // 熄灭失败也要继续释放串口
                }

                uv.Dispose();
            }).Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // 忽略退出时关闭 UV 机的异常
        }

        // 退出前把三色灯/蜂鸣器全部关掉，避免报警声或红灯一直停在输出上。
        // 放到线程池执行：SetOutputAsync 内部有 await，若在 UI 线程同步等待会死锁。
        try
        {
            Task.Run(() => Io.IoHub.TowerLight.SetStateAsync(Io.TowerLightState.Off))
                .Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 忽略退出时关灯/关蜂鸣器的异常
        }

        if (_motionCard is not null)
        {
            // 与上面关灯/关串口一致：放线程池并限时等待，
            // 避免 ShutdownAsync 内部的 await 捕获 UI 上下文后在退出时死锁。
            try
            {
                Task.Run(() => _motionCard.ShutdownAsync())
                    .Wait(TimeSpan.FromSeconds(2));
            }
            catch
            {
                // 忽略退出时释放板卡的异常/超时
            }
        }

        base.OnExit(e);
    }
}
