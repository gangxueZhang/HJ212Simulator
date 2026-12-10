using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using HJ212.Application.Logging;

namespace HJ212.Presentation.Avalonia.Views;

public partial class DiagnosticLogWindow : Window
{
    private bool _disposed;
    private string _logText = string.Empty;

    private static readonly IBrush TimestampBrush = new SolidColorBrush(Color.Parse("#64748B"));
    private static readonly IBrush MetaBrush = new SolidColorBrush(Color.Parse("#475569"));
    private static readonly IBrush InkBrush = new SolidColorBrush(Color.Parse("#0F172A"));
    private static readonly IBrush DebugBrush = new SolidColorBrush(Color.Parse("#64748B"));
    private static readonly IBrush InfoBrush = new SolidColorBrush(Color.Parse("#1D4ED8"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#B45309"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#B91C1C"));
    private static readonly IBrush FatalBrush = new SolidColorBrush(Color.Parse("#991B1B"));
    private static readonly IBrush ExceptionBrush = new SolidColorBrush(Color.Parse("#9A3412"));

    public DiagnosticLogWindow()
    {
        InitializeComponent();
        AppLog.EntryAdded += OnEntryAdded;
        Refresh();
    }

    private void OnEntryAdded(object? sender, DiagEntry entry)
    {
        if (_disposed || AutoRefreshCheck.IsChecked != true) return;
        Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        var textBlock = LogTextBlock;
        if (textBlock is null) return;
        var inlines = textBlock.Inlines ??= new InlineCollection();
        inlines.Clear();

        var plain = new StringBuilder();
        foreach (var e in AppLog.Recent(1000))
        {
            AppendRun(inlines, plain, e.Time.ToString("HH:mm:ss.fff"), TimestampBrush);
            AppendRun(inlines, plain, $" [{e.Level.ToString().ToUpperInvariant().PadRight(5)}]", LevelBrush(e.Level));
            AppendRun(inlines, plain, $" [T{e.ThreadId.ToString().PadLeft(4, '0')}]", MetaBrush);
            AppendRun(inlines, plain, $" {e.Source} | ", MetaBrush);
            AppendRun(inlines, plain, e.Message, InkBrush);
            AppendRun(inlines, plain, "\n", InkBrush);

            if (!string.IsNullOrEmpty(e.ExceptionText))
            {
                AppendRun(inlines, plain, "    异常：", ErrorBrush);
                AppendRun(inlines, plain, e.ExceptionText!.Replace("\n", "\n    ", StringComparison.Ordinal), ExceptionBrush);
                AppendRun(inlines, plain, "\n", InkBrush);
            }
        }

        _logText = plain.ToString();
        if (AutoRefreshCheck.IsChecked == true) ScrollToBottom();
    }

    private static void AppendRun(InlineCollection inlines, StringBuilder plain, string text, IBrush brush)
    {
        if (text.Length == 0) return;
        inlines.Add(new Run(text) { Foreground = brush });
        plain.Append(text);
    }

    private static IBrush LevelBrush(DiagLevel level) => level switch
    {
        DiagLevel.Fatal => FatalBrush,
        DiagLevel.Error => ErrorBrush,
        DiagLevel.Warn => WarnBrush,
        DiagLevel.Info => InfoBrush,
        _ => DebugBrush
    };

    private void ScrollToBottom()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var sv = LogScrollViewer;
            if (sv is null) return;
            sv.Offset = new Vector(sv.Offset.X, Math.Max(0, sv.Extent.Height - sv.Viewport.Height));
        });
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => Refresh();

    private void OnOpenDirectoryClick(object? sender, RoutedEventArgs e) => AppLog.OpenLogDirectory();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null) return;
        await Clipboard.SetTextAsync(_logText);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _disposed = true;
        AppLog.EntryAdded -= OnEntryAdded;
        base.OnClosed(e);
    }
}
