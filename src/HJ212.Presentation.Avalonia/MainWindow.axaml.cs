using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HJ212.Application.Logging;
using HJ212.Presentation.Avalonia.ViewModels;
using HJ212.Presentation.Avalonia.Views;

namespace HJ212.Presentation.Avalonia;

public partial class MainWindow : Window
{
    // 过滤条件变化时 ListBox 会重新绑定并把当前选中项重新加回选中，
    // 这不是用户点击，需要抑制“选中即关闭弹层”，否则一输入文字弹层就消失。
    private bool _suppressPointSelectionHide;
    private bool _suppressInfoSelectionHide;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MainWindowViewModel vm) return;
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.LogCards.CollectionChanged += (_, _) =>
            {
                if (vm.AutoScrollLog)
                    Dispatcher.UIThread.Post(() => LogScrollViewer?.ScrollToEnd());
            };
        };
    }

    private void OnOpenDiagnosticLogClick(object? sender, RoutedEventArgs e)
    {
        AppLog.Info("UI", "用户打开诊断日志窗口");
        var window = new DiagnosticLogWindow();
        window.Show(this);
    }

    private void OnOpenDictionaryClick(object? sender, RoutedEventArgs e)
    {
        AppLog.Info("UI", "用户打开编解码字典窗口");
        if (DataContext is MainWindowViewModel vm)
        {
            var window = new DictionaryWindow(vm);
            window.Show(this);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.PointSearch) or
                              nameof(MainWindowViewModel.FilteredMonitoringPoints))
        {
            _suppressPointSelectionHide = true;
            Dispatcher.UIThread.Post(() => _suppressPointSelectionHide = false);
            return;
        }

        if (e.PropertyName is nameof(MainWindowViewModel.InfoSearch) or
                              nameof(MainWindowViewModel.FilteredInfoFields))
        {
            _suppressInfoSelectionHide = true;
            Dispatcher.UIThread.Post(() => _suppressInfoSelectionHide = false);
        }
    }

    /// <summary>点位下拉弹层打开：清空上次搜索（默认显示全量）并把焦点放到搜索框。</summary>
    private void OnPointFlyoutOpening(object? sender, System.EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.PointSearch = string.Empty;
        Dispatcher.UIThread.Post(() => PointSearchBox?.Focus());
    }

    /// <summary>在下拉列表选中点位后立即关闭弹层（选中即完成，无需再点按钮收起）。</summary>
    private void OnPointListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressPointSelectionHide) return;
        if (e.AddedItems.Count == 0) return;
        if (this.FindControl<DropDownButton>("PointPickerButton")?.Flyout is { } flyout)
            flyout.Hide();
    }

    /// <summary>现场端信息字段下拉打开：清空上次搜索（默认显示全量）并把焦点放到搜索框。</summary>
    private void OnInfoFlyoutOpening(object? sender, System.EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.InfoSearch = string.Empty;
            // 打开时不设置列表选中项，避免初始化选中触发 SelectionChanged 关闭弹层。
            _suppressInfoSelectionHide = true;
            Dispatcher.UIThread.Post(() => InfoSearchBox?.Focus());
            Dispatcher.UIThread.Post(() => _suppressInfoSelectionHide = false);
        }
    }

    /// <summary>在下拉列表选中现场端信息字段后写入选择并关闭弹层。</summary>
    private void OnInfoListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressInfoSelectionHide) return;
        if (e.AddedItems.Count == 0) return;
        if (DataContext is MainWindowViewModel vm && e.AddedItems[0] is InfoFieldRow row)
            vm.SelectedInfoRow = row;
        if (this.FindControl<DropDownButton>("InfoPickerButton")?.Flyout is { } flyout)
            flyout.Hide();
    }

    /// <summary>目标主机下拉打开：重读本机网卡地址，避免网卡变化后列表过期。</summary>
    private void OnHostFlyoutOpening(object? sender, System.EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) vm.RefreshLocalIpAddresses();
    }

    /// <summary>目标主机下拉选中网卡地址后立即回填并关闭弹层。</summary>
    private void OnHostListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0) return;
        if (e.AddedItems[0] is string ip && DataContext is MainWindowViewModel vm)
            vm.Host = ip;
        if (this.FindControl<DropDownButton>("HostPickerButton")?.Flyout is { } flyout)
            flyout.Hide();
    }

    /// <summary>主题下拉打开时记录当前主题索引，用于区分“初始选中”与“用户切换”。</summary>
    private int _themeIndexSnapshot = -1;

    /// <summary>主题下拉打开：记录当前生效主题，避免把打开时的初始选中误判为用户操作。</summary>
    private void OnThemeFlyoutOpening(object? sender, System.EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) _themeIndexSnapshot = vm.ThemeModeIndex;
    }

    /// <summary>主题下拉选中：立即切换主题并收起弹层（选中即完成，无需再点按钮）。</summary>
    private void OnThemeListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0) return;
        if (sender is not ListBox list) return;
        var index = list.SelectedIndex;
        // 与打开时的主题一致说明只是初始选中同步，不是用户切换，不处理也不关闭弹层。
        if (index == _themeIndexSnapshot) return;
        _themeIndexSnapshot = index;
        if (DataContext is MainWindowViewModel vm)
            vm.ThemeModeIndex = index;
        if (this.FindControl<DropDownButton>("ThemePickerButton")?.Flyout is { } flyout)
            flyout.Hide();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        ShutdownTrace.Log("主窗口 Closing：开始退出清理");
        // 保存配置并停止网络会话/心跳/定时任务、释放端口（内部最多等待 2 秒）。
        if (DataContext is MainWindowViewModel vm) vm.ShutdownForAppExit();
        base.OnClosing(e);
        ShutdownTrace.Log("主窗口 Closing：清理完成");
    }

    protected override void OnClosed(EventArgs e)
    {
        ShutdownTrace.Log("主窗口 Closed：窗口已关闭");
        base.OnClosed(e);
        // 退出看门狗：正常关闭路径（Avalonia Shutdown → 主循环结束 → 进程退出）
        // 若因任何原因卡住，4 秒后强制结束进程，确保关窗后不留无窗口后台进程。
        // 正常退出时进程会在 4 秒内消失，看门狗不会触发。
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            ShutdownTrace.Log("退出看门狗触发：正常退出未完成，强制 Environment.Exit(0)");
            Environment.Exit(0);
        });
    }
}
