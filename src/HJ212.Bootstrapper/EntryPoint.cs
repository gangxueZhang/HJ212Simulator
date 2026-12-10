using System.Reflection;
using System.Runtime.ExceptionServices;
using HJ212.Application.Logging;

namespace HJ212.Bootstrapper;

/// <summary>发布入口：组合根负责全局异常兜底，然后启动 Avalonia 应用。</summary>
internal static class EntryPoint
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppLog.Info("启动", $"程序启动：版本={Assembly.GetExecutingAssembly().GetName().Version}，"
            + $"OS={Environment.OSVersion.VersionString}，.NET={Environment.Version}，"
            + $"进程={Environment.ProcessId}，参数={string.Join(' ', args)}");
        AppLog.Info("启动", $"诊断日志目录：{AppLog.Directory}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            AppLog.Fatal("未处理异常", $"AppDomain 未处理异常，终止进程={e.IsTerminating}"
                + (ex is null ? $"（非 Exception 对象：{e.ExceptionObject}）" : $"：{ex.GetType().Name}: {ex.Message}"), ex);
            AppLog.FlushAsync().GetAwaiter().GetResult();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Presentation.Avalonia.ShutdownTrace.Log("ProcessExit 事件：开始刷写诊断日志");
            AppLog.Info("退出", "进程退出事件触发，正在刷写诊断日志");
            AppLog.FlushAsync().GetAwaiter().GetResult();
            Presentation.Avalonia.ShutdownTrace.Log("ProcessExit 事件：刷写完成，进程即将终止");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Warn("未观察异常", $"后台任务未观察异常：{e.Exception.GetType().Name}", e.Exception);
            e.SetObserved();
        };

        try
        {
            Presentation.Avalonia.Program.Main(args);
            Presentation.Avalonia.ShutdownTrace.Log("Program.Main returned (UI loop ended)");
            AppLog.Info("退出", "UI 主循环正常结束");
        }
        catch (Exception ex)
        {
            AppLog.Fatal("启动", $"应用主循环异常退出：{ex.GetType().Name}: {ex.Message}", ex);
            AppLog.FlushAsync().GetAwaiter().GetResult();
            ExceptionDispatchInfo.Capture(ex).Throw();
        }
    }
}
