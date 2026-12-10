using Avalonia.Controls;
using Avalonia.Interactivity;
using HJ212.Presentation.Avalonia.ViewModels;

namespace HJ212.Presentation.Avalonia.Views;

public partial class DictionaryWindow : Window
{
    private readonly MainWindowViewModel? _main;

    // 仅供 Avalonia 设计器/运行时加载器使用；实际打开走带参构造。
    public DictionaryWindow()
    {
        InitializeComponent();
    }

    public DictionaryWindow(MainWindowViewModel main)
    {
        _main = main;
        InitializeComponent();
        DataContext = new DictionaryWindowViewModel(main);
        _main.PropertyChanged += OnMainPropertyChanged;
    }

    /// <summary>报文构造页 CP 变化时，字典窗口的✓状态实时联动。</summary>
    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ManualCp) && DataContext is DictionaryWindowViewModel vm)
            vm.RefreshAddedFlags();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        if (_main is not null) _main.PropertyChanged -= OnMainPropertyChanged;
        base.OnClosed(e);
    }
}
