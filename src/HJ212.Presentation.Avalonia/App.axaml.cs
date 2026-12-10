using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using HJ212.Application.Logging;

namespace HJ212.Presentation.Avalonia;

public partial class App : global::Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        AppLog.Info("启动", "Avalonia 框架初始化完成，开始创建主窗口");
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 关闭主窗口即退出应用：即使字典/诊断日志等子窗口仍打开也一并关闭，
            // 避免主窗口关闭后进程以无窗口状态残留。
            desktop.ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            desktop.Exit += (_, _) =>
            {
                ShutdownTrace.Log("desktop.Exit event");
                AppLog.Info("退出", "Avalonia 桌面应用 Exit 事件");
            };
            desktop.ShutdownRequested += (_, e) =>
            {
                ShutdownTrace.Log($"ShutdownRequested event (Cancel={e.Cancel})");
                AppLog.Info("退出", "收到关闭请求");
            };            try
            {
                // 先建 ViewModel：其构造函数会恢复并应用上次保存的主题，
                // 确保主窗口首次渲染就是目标主题，避免出现一帧默认配色。
                var viewModel = new ViewModels.MainWindowViewModel(new Services.AvaloniaLogExportService());
                desktop.MainWindow = new MainWindow
                {
                    DataContext = viewModel
                };
                AppLog.Info("启动", $"主窗口创建完成；ShutdownMode={desktop.ShutdownMode}");
            }
            catch (Exception ex)
            {
                AppLog.Fatal("启动", $"主窗口创建失败：{ex.GetType().Name}: {ex.Message}", ex);
                throw;
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
