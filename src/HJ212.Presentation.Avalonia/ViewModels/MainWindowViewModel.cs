using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Windows.Input;
using Avalonia.Threading;
using HJ212.Application.Logging;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Commands;
using HJ212.Domain.Protocol;
using HJ212.Domain.Simulation;
using HJ212.Infrastructure.Codec;
using HJ212.Infrastructure.Logging;
using HJ212.Infrastructure.Networking;
using HJ212.Infrastructure.Persistence;
using HJ212.Presentation.Avalonia.Services;

namespace HJ212.Presentation.Avalonia.ViewModels;

/// <summary>附录 B 监测点位在界面上的一行，带“已添加”标记，避免重复勾选。</summary>
public sealed class MonitoringPointRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;

    private bool _isAdded;
    /// <summary>该点位字段是否已写入当前 CP 数据区（以 CP 为真相源）。</summary>
    public bool IsAdded
    {
        get => _isAdded;
        set
        {
            if (_isAdded == value) return;
            _isAdded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAdded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
        }
    }

    public string StatusText => IsAdded ? "✓ 已添加" : "＋ 可添加";
    public string DisplayText => $"{StatusText}  {Code}  {Name}  [{Unit}, {DataType}]";

    /// <summary>供下拉内搜索过滤使用（不含状态前缀，避免前缀干扰匹配）。</summary>
    public override string ToString() => $"{Code} {Name} [{Unit}, {DataType}]";
}

/// <summary>现场端信息字段下拉行：标记该字段是否已写入当前 CP 数据区（以 CP 为真相源）。</summary>
public sealed class InfoFieldRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string OptionText => $"{Code} - {Name}";

    private bool _isAdded;
    public bool IsAdded
    {
        get => _isAdded;
        set
        {
            if (_isAdded == value) return;
            _isAdded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAdded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
        }
    }

    public string StatusText => IsAdded ? "✓ 已插入" : "＋ 可插入";
    public string DisplayText => $"{StatusText}  {Code} - {Name}";
    public override string ToString() => OptionText;
}

internal sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly SimulatorSettings _settings = new();
    private readonly TraceLog _traceLog = new(5000, LogDir);
    private readonly ILogExportService _logExportService;
    private readonly IUserPreferencesStore _preferencesStore;
    private readonly IThemeService _themeService;
    private readonly Func<LogEntry, LogEntryView> _makeCard;
    private CancellationTokenSource? _preferencesSaveCts;
    private bool _loadingPreferences = true;
    private string _configuredKey = "0000000000000000";
    private int _themeModeIndex;
    private static readonly HashSet<string> PersistedPropertyNames =
        typeof(UserPreferences).GetProperties().Select(p => p.Name)
            .Append(nameof(SelectedCommandIndex))
            .Append(nameof(ThemeModeIndex)).ToHashSet(StringComparer.Ordinal);
    // 便携模式：日志放在软件（exe）所在目录，打开软件目录即可查看，无需记住 AppData 路径。
    // 单文件发布的 AppContext.BaseDirectory 即 exe 所在目录，因此对绿色部署同样成立。
    private static string LogDir => Path.Combine(AppContext.BaseDirectory, "logs");

    /// <summary>
    /// 一次性迁移旧版日志：早期版本把日志写在 %LOCALAPPDATA%\HJ212Simulator，
    /// 改为便携模式后搬到软件目录。仅在目标不存在时复制，绝不覆盖软件目录中已有的数据；
    /// 失败时静默跳过（旧文件仍保留），不影响启动。
    /// </summary>
    private static void MigrateLegacyUserData()
    {
        try
        {
            var legacyDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HJ212Simulator");
            if (!Directory.Exists(legacyDir)) return;

            var legacyLogs = Path.Combine(legacyDir, "logs");
            if (Directory.Exists(legacyLogs))
            {
                Directory.CreateDirectory(LogDir);
                foreach (var file in Directory.GetFiles(legacyLogs, "*"))
                {
                    var target = Path.Combine(LogDir, Path.GetFileName(file));
                    if (!File.Exists(target)) File.Copy(file, target);
                }
            }
        }
        catch (Exception)
        {
            // 迁移失败不影响启动；旧数据仍留在原处，不会丢失。
        }
    }
    private FieldDeviceSession? _session;
    private string _status = "未启动";
    private string _connectionStateText = "连接已关闭";
    private string _logFilter = string.Empty;
    private readonly List<LogEntry> _allLogs = [];
    private bool _simpleLogView;
    private bool _autoScrollLog = true;
    private bool _allowManualEdit;
    private string _previewFrame = string.Empty;
    private int _selectedCommandIndex;
    private bool _isReportRunning;
    private string _parseInput = string.Empty;
    private string _parseResult = string.Empty;
    private LogEntryView? _parseResultView;
    private string _parseCrcHex = string.Empty;
    private string _parseErrorText = string.Empty;

    public MainWindowViewModel(
        ILogExportService? logExportService = null,
        IUserPreferencesStore? preferencesStore = null,
        IThemeService? themeService = null)
    {
        AppLog.Info("UI", $"主窗口 ViewModel 初始化：程序目录={AppContext.BaseDirectory}");
        _logExportService = logExportService ?? new AvaloniaLogExportService();
        _preferencesStore = preferencesStore ?? JsonUserPreferencesStore.CreateDefault();
        _themeService = themeService ?? new AvaloniaThemeService();
        MigrateLegacyUserData(); // 旧版 AppData 数据 → 软件目录（便携模式）
        ConnectCommand = new RelayCommand(async () => await ConnectAsync(), _ => CanConnect());
        DisconnectCommand = new RelayCommand(async () => await DisconnectAsync(), _ => CanDisconnect());
        SendCommand = new RelayCommand(async () => await SendAsync());
        ClearLogCommand = new RelayCommand(() =>
        {
            Logs.Clear(); LogCards.Clear(); _allLogs.Clear(); _traceLog.Clear();
        });
        ExportLogCommand = new RelayCommand(async () => await ExportLogAsync());
        CopyLogCommand = new RelayCommand(async () => await CopyLogAsync());
        CopyLogEntryCommand = new RelayCommand(p => CopySingleLog(p as LogEntryView));
        _makeCard = entry => new LogEntryView(entry, CopyLogEntryCommand, !_simpleLogView);
        NewQnCommand = new RelayCommand(() => ManualQn = Qn.Now().Value);
        ParseCommand = new RelayCommand(() => ParseFrame());
        CopyParseResultCommand = new RelayCommand(async () => await CopyParseResultAsync());
        StartReportCommand = new RelayCommand(() => SetReport(true), _ => CanStartReport());
        StopReportCommand = new RelayCommand(() => SetReport(false), _ => CanStopReport());
        // 「插入点位」统一走 InsertFactorCommand（命令名保留以兼容既有绑定），避免入口重复。
        InsertFactorCommand = new RelayCommand(AddSelectedPoint, _ => CanAddSelectedPoint());
        InsertInfoCommand = new RelayCommand(InsertSelectedInfo, _ => CanInsertSelectedInfo());
        RemoveInfoCommand = new RelayCommand(RemoveSelectedInfo, _ => CanRemoveSelectedInfo());
        RemovePointCommand = new RelayCommand(RemoveSelectedPoint, _ => CanRemoveSelectedPoint());

        _traceLog.EntryAdded += (_, entry) => Dispatcher.UIThread.Post(() =>
        {
            if (_allLogs.Count >= 5000) _allLogs.RemoveAt(0);
            _allLogs.Add(entry);
            if (MatchesFilter(entry))
            {
                Logs.Add(entry);
                LogCards.Add(_makeCard(entry));
            }
        });

        // 先恢复到后备字段，再重建命令/点位，避免恢复过程中反复套用模板和写配置。
        var savedPreferences = RestorePreferenceFields();
        ApplyTheme(); // 恢复上次保存的主题外观（缺省跟随系统），须早于窗口首次显示
        RefreshLocalIpAddresses();
        UpdateLocalEndPoint();
        // 单一命令入口：按当前协议版本构建命令列表，默认选中各版均支持的 2011。
        RebuildCommandVariantsForVersion();
        RestoreCommandFields(savedPreferences);
        // 启动时必须构建一次点位列表：_stIndex 用字段初始化器赋值不会触发 setter，
        // 而 RebuildMonitoringPoints 只在 setter/插入/移除时调用，否则下拉始终为空、按钮置灰。
        RebuildMonitoringPoints();
        SyncStationIdentity();
        SyncRuntimeSettings();
        _settings.ProtocolVersion = CurrentVersion;
        if (!IsHeartbeatSupported) _autoHeartbeat = false;
        _settings.AutoHeartbeat = _autoHeartbeat && IsHeartbeatSupported;
        _settings.EnableHandshake = _enableHandshake && IsHandshakeSupported;
        ApplyKeyConfiguration();
        RefreshOptionAvailabilityMarks(); // 初始化两个下拉的 ✓/✗ 联动标记
        RefreshPreview();
        if (savedPreferences?.AllowManualEdit == true && !string.IsNullOrEmpty(savedPreferences.PreviewFrame))
            _previewFrame = savedPreferences.PreviewFrame;
        RefreshReportCommands(); // 初始未连接，开始/停止按钮均不可用
        if (savedPreferences is not null) Status = "已恢复上次配置";
        _loadingPreferences = false;
        AppLog.Info("UI", $"主窗口 ViewModel 初始化完成：默认 CN={ManualCn}，恢复配置={savedPreferences is not null}");
    }

    /// <summary>把配置文件恢复到后备字段；setter 联动在命令集合重建后统一执行。</summary>
    private UserPreferences? RestorePreferenceFields()
    {
        UserPreferences? p;
        try { p = _preferencesStore.Load(); }
        catch (Exception ex)
        {
            AppLog.Warn("配置", "读取上次配置失败，本次使用默认配置", ex);
            return null;
        }
        if (p is null) return null;

        _modeIndex = Math.Clamp(p.ModeIndex ?? _modeIndex, 0, ModeOptions.Length - 1);
        _host = p.Host ?? _host;
        _port = p.Port ?? _port;
        _timeoutSeconds = p.TimeoutSeconds ?? _timeoutSeconds;
        _retryCount = p.RetryCount ?? _retryCount;
        _dataUploadNeedAck = p.DataUploadNeedAck ?? _dataUploadNeedAck;
        _reportSeconds = Math.Max(1, p.ReportSeconds ?? _reportSeconds);
        _reportCount = Math.Max(0, p.ReportCount ?? _reportCount);
        _autoHeartbeat = p.AutoHeartbeat ?? _autoHeartbeat;
        _heartbeatSeconds = p.HeartbeatSeconds ?? _heartbeatSeconds;
        _enableHandshake = p.EnableHandshake ?? _enableHandshake;
        _standardIndex = Math.Clamp(p.StandardIndex ?? _standardIndex, 0, StandardOptions.Length - 1);
        if (int.TryParse(p.StIndex, out var stIndex) && stIndex >= 0 && stIndex < StCodes.Length)
            _stIndex = stIndex.ToString();
        _mn = p.Mn ?? _mn;
        _pw = p.Pw ?? _pw;
        _key = p.Key ?? _key;
        _configuredKey = _key;
        _enableSm4 = p.EnableSm4 ?? _enableSm4;
        _manualCn = p.ManualCn ?? _manualCn;
        _activeVariantId = p.CommandVariantId ?? string.Empty;
        _autoRefreshQn = p.AutoRefreshQn ?? _autoRefreshQn;
        _enableAutoFragment = p.EnableAutoFragment ?? _enableAutoFragment;
        _maxFragmentBytes = p.MaxFragmentBytes ?? _maxFragmentBytes;
        _responseCp3018 = p.ResponseCp3018 ?? _responseCp3018;
        _responseCp3019 = p.ResponseCp3019 ?? _responseCp3019;
        _responseCp3020 = p.ResponseCp3020 ?? _responseCp3020;
        _faultIndex = Math.Clamp(p.FaultIndex ?? _faultIndex, 0, FaultOptions.Length - 1);
        _faultProbability = Math.Clamp(p.FaultProbability ?? _faultProbability, 0, 100);
        _suppressAck = p.SuppressAck ?? _suppressAck;
        _dropData = p.DropData ?? _dropData;
        _allowManualEdit = p.AllowManualEdit ?? _allowManualEdit;
        _simpleLogView = p.SimpleLogView ?? _simpleLogView;
        _autoScrollLog = p.AutoScrollLog ?? _autoScrollLog;
        _logFilter = p.LogFilter ?? _logFilter;
        _themeModeIndex = (int)AppThemeModes.FromId(p.ThemeMode);
        return p;
    }

    /// <summary>命令集合重建后恢复 CP 和标志；若命令不被当前版本支持，则保留安全回退命令的模板。</summary>
    private void RestoreCommandFields(UserPreferences? p)
    {
        if (p is null || !string.Equals(p.ManualCn, ManualCn, StringComparison.Ordinal)) return;
        _manualCp = p.ManualCp ?? _manualCp;
        _manualNeedReply = p.ManualNeedReply ?? _manualNeedReply;
        _manualReupload = p.ManualReupload ?? _manualReupload;
        _manualFragment = p.ManualFragment ?? _manualFragment;
        _manualPnum = p.ManualPnum ?? _manualPnum;
        _manualPno = p.ManualPno ?? _manualPno;
    }

    private UserPreferences CapturePreferences() => new()
    {
        ModeIndex = ModeIndex,
        Host = Host,
        Port = Port,
        TimeoutSeconds = TimeoutSeconds,
        RetryCount = RetryCount,
        DataUploadNeedAck = DataUploadNeedAck,
        ReportSeconds = ReportSeconds,
        ReportCount = ReportCount,
        AutoHeartbeat = AutoHeartbeat,
        HeartbeatSeconds = HeartbeatSeconds,
        EnableHandshake = EnableHandshake,
        StandardIndex = StandardIndex,
        StIndex = StIndex,
        Mn = Mn,
        Pw = Pw,
        Key = _configuredKey,
        EnableSm4 = EnableSm4,
        ManualCn = ManualCn,
        CommandVariantId = _activeVariantId,
        ManualCp = ManualCp,
        AutoRefreshQn = AutoRefreshQn,
        ManualNeedReply = ManualNeedReply,
        ManualReupload = ManualReupload,
        ManualFragment = ManualFragment,
        ManualPnum = ManualPnum,
        ManualPno = ManualPno,
        AllowManualEdit = AllowManualEdit,
        PreviewFrame = AllowManualEdit ? PreviewFrame : string.Empty,
        EnableAutoFragment = EnableAutoFragment,
        MaxFragmentBytes = MaxFragmentBytes,
        ResponseCp3018 = ResponseCp3018,
        ResponseCp3019 = ResponseCp3019,
        ResponseCp3020 = ResponseCp3020,
        FaultIndex = FaultIndex,
        FaultProbability = FaultProbability,
        SuppressAck = SuppressAck,
        DropData = DropData,
        SimpleLogView = SimpleLogView,
        AutoScrollLog = AutoScrollLog,
        LogFilter = LogFilter,
        ThemeMode = AppThemeModes.ToId((AppThemeMode)_themeModeIndex)
    };

    /// <summary>配置变化后延迟合并写入，避免文本框每输入一个字符都写一次磁盘。</summary>
    private void SchedulePreferencesSave()
    {
        if (_loadingPreferences) return;
        _preferencesSaveCts?.Cancel();
        _preferencesSaveCts = new CancellationTokenSource();
        _ = SavePreferencesAfterDelayAsync(_preferencesSaveCts.Token);
    }

    private async Task SavePreferencesAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(500, ct);
            SavePreferences();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Error("配置", "自动保存配置失败", ex); }
    }

    /// <summary>立即保存配置；窗口关闭和延迟自动保存共用此入口。</summary>
    public void SavePreferences()
    {
        if (_loadingPreferences) return;
        try { _preferencesStore.Save(CapturePreferences()); }
        catch (Exception ex) { AppLog.Error("配置", "保存配置失败", ex); }
    }

    /// <summary>窗口关闭时取消尚未执行的延迟保存，并写入最新界面值。</summary>
    public void FlushPreferences()
    {
        _preferencesSaveCts?.Cancel();
        SavePreferences();
    }

    /// <summary>
    /// 应用退出前的资源清理：保存配置，停止网络会话（取消心跳/定时/接收循环、
    /// 释放 Socket 与监听端口）。会话停止放在线程池执行，避免其内部 await 捕获
    /// UI SynchronizationContext 后与“正在关闭的 UI 线程”互相等待形成死锁；
    /// UI 线程最多等待 2 秒，超时由进程退出兜底（操作系统回收端口与句柄）。
    /// </summary>
    public void ShutdownForAppExit()
    {
        try
        {
            FlushPreferences();
            var session = _session;
            _session = null;
            IsReportRunning = false;
            if (session is not null)
            {
                var disposeTask = Task.Run(async () => await session.DisposeAsync());
                Task.WhenAny(disposeTask, Task.Delay(2000)).GetAwaiter().GetResult();
            }
            _traceLog.Dispose();
            AppLog.Info("退出", "应用退出清理完成");
        }
        catch (Exception ex)
        {
            AppLog.Error("退出", "应用退出清理失败", ex);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<MonitoringPointRow> MonitoringPoints { get; } = [];

    private int _selectedPointIndex = -1;
    private string _pointSearch = string.Empty;
    /// <summary>点位下拉内嵌搜索文本；变化时刷新下拉列表 FilteredMonitoringPoints。</summary>
    public string PointSearch
    {
        get => _pointSearch;
        set
        {
            if (_pointSearch == value) return;
            _pointSearch = value ?? string.Empty;
            OnChanged();
            OnChanged(nameof(FilteredMonitoringPoints));
        }
    }

    /// <summary>下拉内按编码/名称模糊过滤后的点位列表（含 ✓ 状态）。</summary>
    public IEnumerable<MonitoringPointRow> FilteredMonitoringPoints
    {
        get
        {
            var keyword = _pointSearch.Trim();
            if (keyword.Length == 0) return MonitoringPoints;
            return MonitoringPoints.Where(p =>
                p.Code.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                p.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                p.Unit.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>下拉按钮上显示的当前选中的点位文本。</summary>
    public string SelectedPointDisplay => SelectedPoint?.DisplayText ?? "点击选择监测点位（支持搜索）";

    /// <summary>是否已选中点位：下拉按钮据此切换“占位提示(灰)”与“已选点位(深色)”文字。</summary>
    public bool HasSelectedPoint => SelectedPoint is not null;

    /// <summary>AutoCompleteBox 选中的点位对象，与 SelectedPointIndex 双向桥接。</summary>
    public MonitoringPointRow? SelectedPointRow
    {
        get => SelectedPointIndex >= 0 && SelectedPointIndex < MonitoringPoints.Count
            ? MonitoringPoints[SelectedPointIndex]
            : null;
        set => SelectedPointIndex = value is null ? -1 : MonitoringPoints.IndexOf(value);
    }

    public int SelectedPointIndex
    {
        get => _selectedPointIndex;
        set
        {
            if (_selectedPointIndex == value) return;
            _selectedPointIndex = value;
            OnChanged();
            OnChanged(nameof(SelectedPoint));
            OnChanged(nameof(SelectedPointRow));
            OnChanged(nameof(SelectedPointDisplay));
            OnChanged(nameof(HasSelectedPoint));
            (InsertFactorCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RemovePointCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public MonitoringPointRow? SelectedPoint =>
        SelectedPointIndex >= 0 && SelectedPointIndex < MonitoringPoints.Count
            ? MonitoringPoints[SelectedPointIndex]
            : null;

    private int _selectedInfoIndex;
    public int SelectedInfoIndex
    {
        get => _selectedInfoIndex;
        set
        {
            if (_selectedInfoIndex == value) return;
            _selectedInfoIndex = value;
            OnChanged();
            OnChanged(nameof(SelectedInfoField));
            OnChanged(nameof(SelectedInfoRow));
            OnChanged(nameof(SelectedInfoDisplay));
            OnChanged(nameof(HasSelectedInfo));
            (InsertInfoCommand as RelayCommand)?.RaiseCanExecuteChanged();
            (RemoveInfoCommand as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string SelectedInfoField =>
        SelectedInfoIndex >= 0 && SelectedInfoIndex < FieldInfoOptions.Count
            ? FieldInfoOptions[SelectedInfoIndex].Code
            : FieldInfoOptions.Count > 0 ? FieldInfoOptions[0].Code : string.Empty;

    private string _infoSearch = string.Empty;
    /// <summary>现场端信息字段下拉内嵌搜索文本；变化时刷新 FilteredInfoFields。</summary>
    public string InfoSearch
    {
        get => _infoSearch;
        set
        {
            if (_infoSearch == value) return;
            _infoSearch = value ?? string.Empty;
            OnChanged();
            OnChanged(nameof(FilteredInfoFields));
        }
    }

    /// <summary>下拉内按编码/名称模糊过滤后的现场端信息字段列表（含 ✓ 状态）。</summary>
    public IEnumerable<InfoFieldRow> FilteredInfoFields
    {
        get
        {
            var keyword = _infoSearch.Trim();
            if (keyword.Length == 0) return FieldInfoOptions;
            return FieldInfoOptions.Where(f =>
                f.Code.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                f.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>下拉列表选中项与 SelectedInfoIndex 双向桥接；过滤重绑时收到 null 不清空已选字段。</summary>
    public InfoFieldRow? SelectedInfoRow
    {
        get => SelectedInfoIndex >= 0 && SelectedInfoIndex < FieldInfoOptions.Count
            ? FieldInfoOptions[SelectedInfoIndex]
            : null;
        set
        {
            if (value is null) return;
            var index = FieldInfoOptions.IndexOf(value);
            if (index >= 0) SelectedInfoIndex = index;
        }
    }

    /// <summary>下拉按钮上显示的当前选中字段文本。</summary>
    public string SelectedInfoDisplay =>
        SelectedInfoRow?.OptionText ?? "点击选择现场端信息字段（可搜索）";

    /// <summary>是否已选中现场端信息字段。</summary>
    public bool HasSelectedInfo => SelectedInfoRow is not null;

    public ObservableCollection<LogEntry> Logs { get; } = [];
    /// <summary>卡片式日志视图，与 Logs 同步，供结构化日志区绑定。</summary>
    public ObservableCollection<LogEntryView> LogCards { get; } = [];

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand SendCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand ExportLogCommand { get; }
    public ICommand CopyLogCommand { get; }
    public ICommand CopyLogEntryCommand { get; }
    public ICommand NewQnCommand { get; }
    public ICommand ParseCommand { get; }
    public ICommand CopyParseResultCommand { get; }
    public ICommand StartReportCommand { get; }
    public ICommand StopReportCommand { get; }
    public ICommand InsertFactorCommand { get; }
    public ICommand InsertInfoCommand { get; }
    public ICommand RemoveInfoCommand { get; }
    public ICommand RemovePointCommand { get; }

    public string[] ModeOptions { get; } = ["现场机（采集器/客户端）", "现场机（监听服务端）"];
    public string[] FaultOptions { get; } = ["无", "CRC 错误", "长度偏大", "长度偏小", "字段错误", "半包断流", "重复帧"];
    private static readonly string[] StCodes = StCatalog.All.Select(s => s.Code).ToArray();

    // 下拉项：淡绿色块表示自身有点位编码/能力，文字标记表示当前组合可用性。
    // 用 ObservableCollection + 差量替换（索引与数量不变），避免 SelectedIndex 绑定被重绑清空。
    public ObservableCollection<ComboBoxOptionRow> StOptions { get; } =
        new(StCatalog.All.Select(s => new ComboBoxOptionRow($"{s.Code} {s.Name}")).ToArray());
    public ObservableCollection<InfoFieldRow> FieldInfoOptions { get; } =
    [
        new InfoFieldRow { Code = "DataTime", Name = "数据时间" },
        new InfoFieldRow { Code = "SystemTime", Name = "系统时间" },
        .. FieldInfoCatalog.All.Select(i => new InfoFieldRow { Code = i.Code, Name = i.Name })
    ];
    public string[] StandardOptions { get; } = ["HJ 212—2025", "HJ/T 212—2005", "HJ 212—2017"];

    // 命令下拉是 CN 的唯一入口：项本身就带 CN 数字与中文名，选中即套用附录 C 固定 CP。
    // 原「快捷模板」与「命令 CN 文本框」已合并至此，避免三者指向不同 CN。
    // 命令下拉只展示现场机可主动发送的命令；9011~9014 为自动应答，不作为手工发送项。
    private CommandCpVariant[] CommandVariants = [];
    public ObservableCollection<ComboBoxOptionRow> CommandOptions { get; } = [];

    private int _modeIndex;
    public int ModeIndex
    {
        get => _modeIndex;
        set
        {
            if (_modeIndex == value) return;
            _modeIndex = value;
            OnChanged();
            UpdateLocalEndPoint();
            OnChanged(nameof(RemoteEndPoint));
        }
    }

    private string _host = "127.0.0.1";
    /// <summary>目标主机地址：可自由填写，也可从下拉选择本机网卡 IPv4（本机自测用）。</summary>
    public string Host
    {
        get => _host;
        set { if (_host == value) return; _host = value; OnChanged(); }
    }

    /// <summary>本机所有活动网卡的 IPv4 地址（含回环），供目标主机下拉选择。</summary>
    public ObservableCollection<string> LocalIpAddresses { get; } = [];

    /// <summary>重新读取本机网卡 IPv4；下拉打开时调用，保证拿到最新地址。</summary>
    public void RefreshLocalIpAddresses()
    {
        var addresses = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                        addresses.Add(unicast.Address.ToString());
                }
            }
        }
        catch { /* 网卡读取失败时至少保留回环地址 */ }

        // 回环置顶，便于本机自测；其余去重后追加。
        var options = new List<string> { "127.0.0.1" };
        options.AddRange(addresses.Distinct().Where(ip => ip != "127.0.0.1"));

        // 差量更新，避免 Clear() 导致 ListBox 选中态丢失（进而误清空 Host）。
        for (var i = LocalIpAddresses.Count - 1; i >= 0; i--)
            if (!options.Contains(LocalIpAddresses[i])) LocalIpAddresses.RemoveAt(i);
        for (var i = 0; i < options.Count; i++)
            if (i >= LocalIpAddresses.Count) LocalIpAddresses.Add(options[i]);
            else if (LocalIpAddresses[i] != options[i]) LocalIpAddresses[i] = options[i];
    }

    private string _port = "8000";
    public string Port
    {
        get => _port;
        set
        {
            if (_port == value) return;
            _port = value;
            OnChanged();
            UpdateLocalEndPoint();
            OnChanged(nameof(RemoteEndPoint));
        }
    }
    private string _mn = MnCode.Sample;
    public string Mn
    {
        get => _mn;
        set
        {
            if (_mn == value) return;
            _mn = value;
            OnChanged();
            SyncStationIdentity();
            RefreshPreview();
        }
    }
    private string _stIndex = Array.IndexOf(StCodes, StCode.Water).ToString();
    public string StIndex
    {
        get => _stIndex;
        set
        {
            if (_stIndex == value) return;
            _stIndex = value;
            RebuildMonitoringPoints();
            ReRenderCurrentCpForSt(); // CP 示例点位须跟随 ST 类别（a 废气 / w 废水 / d 噪声）
            RefreshOptionAvailabilityMarks(); // 两个下拉的色块/标记按新系统重算
            OnChanged(nameof(StIndex));
            OnChanged(nameof(CurrentStCode));
            OnChanged(nameof(CurrentStDisplay));
            OnChanged(nameof(Is2025OnlySt));
            OnChanged(nameof(VersionHint));
            OnChanged(nameof(MonitoringPointTip));
            OnChanged(nameof(CurrentStHasPoints));
            SyncStationIdentity(); // ST 变更即时反映到运行中的会话（心跳/定时上传等）
            RefreshPreview(); // ST 切换须即时反映到报文预览的 ST 字段
            SyncSelectedRowsFromIndexes();
        }
    }

    // 下拉改用 SelectedItem 绑定：顶部收起框由 SelectedItem 引用变化触发重渲染，
    // 而索引仍是业务真相源（大量逻辑依赖 StIndex/SelectedCommandIndex）。
    // 二者通过下面两个属性与 SyncSelectedRowsFromIndexes 单向同步，避免循环。
    private ComboBoxOptionRow? _selectedStRow;
    public ComboBoxOptionRow? SelectedStRow
    {
        get => _selectedStRow;
        set
        {
            if (ReferenceEquals(_selectedStRow, value)) return;
            _selectedStRow = value;
            OnChanged(nameof(SelectedStRow));
            if (value is null) return; // 替换行对象瞬间 ComboBox 会写回 null，忽略
            var idx = StOptions.IndexOf(value);
            if (idx >= 0 && idx.ToString() != _stIndex) StIndex = idx.ToString();
        }
    }

    private ComboBoxOptionRow? _selectedCommandRow;
    public ComboBoxOptionRow? SelectedCommandRow
    {
        get => _selectedCommandRow;
        set
        {
            if (ReferenceEquals(_selectedCommandRow, value)) return;
            _selectedCommandRow = value;
            OnChanged(nameof(SelectedCommandRow));
            if (value is null) return;
            var idx = CommandOptions.IndexOf(value);
            if (idx >= 0 && idx != _selectedCommandIndex) SelectedCommandIndex = idx;
        }
    }

    /// <summary>按业务索引把选中行引用指向集合中的当前对象（直写字段，避免触发 setter 联动）。</summary>
    private void SyncSelectedRowsFromIndexes()
    {
        var stIdx = int.TryParse(_stIndex, out var i) ? i : -1;
        var stRow = stIdx >= 0 && stIdx < StOptions.Count ? StOptions[stIdx] : null;
        if (!ReferenceEquals(_selectedStRow, stRow))
        {
            _selectedStRow = stRow;
            OnChanged(nameof(SelectedStRow));
        }
        var cmdRow = _selectedCommandIndex >= 0 && _selectedCommandIndex < CommandOptions.Count
            ? CommandOptions[_selectedCommandIndex] : null;
        if (!ReferenceEquals(_selectedCommandRow, cmdRow))
        {
            _selectedCommandRow = cmdRow;
            OnChanged(nameof(SelectedCommandRow));
        }
    }

    /// <summary>当前系统编码（表 7）。</summary>
    public string CurrentStCode
    {
        get
        {
            var index = int.TryParse(_stIndex, out var i) ? i : -1;
            return index >= 0 && index < StCodes.Length ? StCodes[index] : StCode.Water;
        }
    }

    public string CurrentStDisplay => $"{CurrentStCode} {StCatalog.DisplayName(CurrentStCode)}";

    /// <summary>当前 ST 在附录 B 中是否定义了监测点位编码；土壤/振动/电磁/生态等系统无编码。</summary>
    public bool CurrentStHasPoints => MonitoringPointCatalog.ForSt(CurrentStCode).Count > 0;

    public string MonitoringPointTip
    {
        get
        {
            var suffixTip = $"当前命令插入字段：{string.Join("/", CurrentVariant?.PointFieldSuffixes ?? ["Rtd", "Flag"])}；";
            return CurrentStHasPoints
                ? $"当前 ST：{CurrentStDisplay}；点位来自 HJ 212—2025 附录 B，仅显示该系统类别的点位（大气→a 废气、地表水→w 废水等）。CP 示例点位已随 ST 同步。{suffixTip}带 xx 的编码为设备编号，01～99，请按需修改。"
                : $"当前 ST：{CurrentStDisplay}；附录 B 未定义该系统 ST 的监测点位编码，点位库为空。CP 未套用示例点位，PolId 已留空，请按实际手工填写监测点位字段。{suffixTip}";
        }
    }
    private string _pw = "123456";
    public string Pw
    {
        get => _pw;
        set
        {
            if (_pw == value) return;
            _pw = value;
            OnChanged();
            SyncStationIdentity();
            RefreshPreview();
        }
    }
    private string _key = "0000000000000000";
    public string Key
    {
        get => _key;
        set
        {
            if (_key == value) return;
            _key = value;
            _configuredKey = value ?? string.Empty;
            OnChanged();
            OnChanged(nameof(KeyValidationText));
            OnChanged(nameof(IsKeyValid));
            ApplyKeyConfiguration();
        }
    }

    /// <summary>
    /// 用户显式修改密钥（或版本/SM4 开关影响加密策略）时，把生效配置写入 settings 并重配会话密钥表。
    /// 与 1014 设备下发不同：用户改配置是全局意图，所有 MN 槽位都回到新配置。
    /// </summary>
    private void ApplyKeyConfiguration()
    {
        var configured = IsEncryptionSupported && EnableSm4 ? (_key ?? string.Empty).Trim() : string.Empty;
        _settings.InitialKey = configured;
        _settings.Key = configured;
        _session?.ConfigureKey(configured);
        RefreshPreview();
    }

    /// <summary>1014 下发新密钥时只更新文本框显示为设备当前值，不重配全局密钥表（否则会抹掉其它 MN 的槽位）。</summary>
    private void ShowDeviceKey(string newKey)
    {
        if (_key != newKey)
        {
            _key = newKey;
            OnChanged();
            OnChanged(nameof(KeyValidationText));
            OnChanged(nameof(IsKeyValid));
        }
        RefreshPreview();
    }
    /// <summary>密钥长度校验提示：SM4 要求 16 字节（16 个 ASCII 字符）。</summary>
    public string KeyValidationText => IsKeyValid
        ? "✓ 当前 16 位（密钥有效）"
        : $"✗ 当前 {_key?.Length ?? 0} 位（需 16 位密钥）";
    public bool IsKeyValid => (_key?.Length ?? 0) == 16;
    private bool _autoHeartbeat = true;
    public bool AutoHeartbeat
    {
        get => _autoHeartbeat;
        set
        {
            if (_autoHeartbeat == value) return;
            _autoHeartbeat = value;
            OnChanged();
            OnChanged(nameof(HeartbeatStatusText));
            var effective = value && IsHeartbeatSupported;
            _settings.AutoHeartbeat = effective;
            // 会话已运行时即时启停心跳；2005/2017 无 9015，勾选也不允许实际发送。
            _session?.SetHeartbeat(effective);
        }
    }
    /// <summary>心跳开关的实时状态，明确显示报文参数构造页选择的协议版本。</summary>
    public string HeartbeatStatusText => !IsHeartbeatSupported
        ? $"{Flag.Versions.NameOf(CurrentVersion)}：无 9015 心跳命令，已自动关闭（仅 2025 支持）"
        : !_autoHeartbeat ? $"{Flag.Versions.NameOf(CurrentVersion)}：已关闭（不发心跳）"
        : _session is null ? $"{Flag.Versions.NameOf(CurrentVersion)}：已启用（未连接，连接后开始）"
        : $"{Flag.Versions.NameOf(CurrentVersion)}：运行中（每 {Math.Max(1, int.TryParse(_heartbeatSeconds, out var s) ? s : 60)} 秒）";
    private string _heartbeatSeconds = "60";
    public string HeartbeatSeconds
    {
        get => _heartbeatSeconds;
        set
        {
            if (_heartbeatSeconds == value) return;
            _heartbeatSeconds = value;
            OnChanged();
            OnChanged(nameof(HeartbeatStatusText));
            var seconds = int.TryParse(value, out var h) ? Math.Max(1, h) : 60;
            _settings.HeartbeatSeconds = seconds;
            // 周期变更即时生效：重建心跳 timer（PeriodicTimer 在创建时锁定周期）。
            if (_autoHeartbeat && _session is not null)
            {
                _session.SetHeartbeat(false);
                _session.SetHeartbeat(true);
            }
        }
    }
    private int _reportSeconds = 10;
    public int ReportSeconds
    {
        get => _reportSeconds;
        set { if (_reportSeconds == value) return; _reportSeconds = value; OnChanged(); SyncRuntimeSettings(); }
    }
    /// <summary>推送次数上限（0=持续推送）。</summary>
    private int _reportCount;
    public int ReportCount
    {
        get => _reportCount;
        set { if (_reportCount == value) return; _reportCount = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private bool _enableHandshake;
    public bool EnableHandshake
    {
        get => _enableHandshake;
        set { if (_enableHandshake == value) return; _enableHandshake = value; OnChanged(); SyncRuntimeSettings(); }
    }

    private string _timeoutSeconds = "10";
    public string TimeoutSeconds
    {
        get => _timeoutSeconds;
        set { if (_timeoutSeconds == value) return; _timeoutSeconds = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private string _retryCount = "3";
    public string RetryCount
    {
        get => _retryCount;
        set { if (_retryCount == value) return; _retryCount = value; OnChanged(); SyncRuntimeSettings(); }
    }

    private bool _enableSm4 = true;
    public bool EnableSm4
    {
        get => _enableSm4;
        set
        {
            if (_enableSm4 == value) return;
            _enableSm4 = value;
            OnChanged();
            ApplyKeyConfiguration();
        }
    }
    private bool _enableAutoFragment = true;
    public bool EnableAutoFragment
    {
        get => _enableAutoFragment;
        set { if (_enableAutoFragment == value) return; _enableAutoFragment = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private string _maxFragmentBytes = "1024";
    public string MaxFragmentBytes
    {
        get => _maxFragmentBytes;
        set { if (_maxFragmentBytes == value) return; _maxFragmentBytes = value; OnChanged(); SyncRuntimeSettings(); }
    }
    /// <summary>数据上传报文 Flag.D：是否需要上位机 9014 应答（附录 C.55~C.58）。</summary>
    private bool _dataUploadNeedAck = true;
    public bool DataUploadNeedAck
    {
        get => _dataUploadNeedAck;
        set { if (_dataUploadNeedAck == value) return; _dataUploadNeedAck = value; OnChanged(); SyncRuntimeSettings(); }
    }

    // 现场机应答 CP 模板（3018/3019/3020）：取代原 4 个散字段。
    // {PolId} 优先取请求 CP，请求未带时用 {PolId:默认值}；{Now14} 为当前时间。
    private string _responseCp3018 = SimulatorSettings.DefaultResponseCp3018;
    public string ResponseCp3018
    {
        get => _responseCp3018;
        set { if (_responseCp3018 == value) return; _responseCp3018 = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private string _responseCp3019 = SimulatorSettings.DefaultResponseCp3019;
    public string ResponseCp3019
    {
        get => _responseCp3019;
        set { if (_responseCp3019 == value) return; _responseCp3019 = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private string _responseCp3020 = SimulatorSettings.DefaultResponseCp3020;
    public string ResponseCp3020
    {
        get => _responseCp3020;
        set { if (_responseCp3020 == value) return; _responseCp3020 = value; OnChanged(); SyncRuntimeSettings(); }
    }

    private string _manualPnum = "2";
    public string ManualPnum
    {
        get => _manualPnum;
        set { if (_manualPnum == value) return; _manualPnum = value; OnChanged(); RefreshPreview(); }
    }
    private string _manualPno = "1";
    public string ManualPno
    {
        get => _manualPno;
        set { if (_manualPno == value) return; _manualPno = value; OnChanged(); RefreshPreview(); }
    }
    private int _standardIndex;
    public int StandardIndex
    {
        get => _standardIndex;
        set
        {
            if (_standardIndex == value) return;
            _standardIndex = value;
            OnChanged();
            OnChanged(nameof(CurrentVersion));
            OnChanged(nameof(IsEncryptionSupported));
            OnChanged(nameof(IsHeartbeatSupported));
            OnChanged(nameof(IsHandshakeSupported));
            OnChanged(nameof(HandshakeStatusText));
            OnChanged(nameof(HeartbeatStatusText));
            OnChanged(nameof(VersionHint));
            OnChanged(nameof(Is2025OnlySt));
            OnChanged(nameof(ManualCommandDescription));
            // 实时同步版本到运行中会话：心跳/握手/自动应答每次都读 _settings.ProtocolVersion。
            _settings.ProtocolVersion = CurrentVersion;
            _settings.EnableHandshake = EnableHandshake && IsHandshakeSupported;
            // 版本切换同时改变网络页的可见开关，不能只把已勾选的复选框置灰。
            // 切到无 9015 的版本时明确取消勾选；切回 2025 不自动恢复，避免意外恢复后台发包。
            if (!IsHeartbeatSupported && _autoHeartbeat)
            {
                _autoHeartbeat = false;
                OnChanged(nameof(AutoHeartbeat));
            }
            _settings.AutoHeartbeat = _autoHeartbeat && IsHeartbeatSupported;
            _session?.SetHeartbeat(_settings.AutoHeartbeat);
            RebuildCommandVariantsForVersion();
            ApplyKeyConfiguration();
            RefreshPreview();
        }
    }

    /// <summary>当前选中版本对应的 Flag 版本号（0=2005, 1=2017, 2=2025）。</summary>
    public int CurrentVersion => Flag.Versions.FromName(
        StandardIndex >= 0 && StandardIndex < StandardOptions.Length ? StandardOptions[StandardIndex] : null);

    /// <summary>仅 2025 版支持 SM4 数据加密。</summary>
    public bool IsEncryptionSupported => Flag.Versions.SupportsEncryption(CurrentVersion);

    /// <summary>9015 心跳与 1001 上传硬件序号均为 2025 新增的现场机上行命令。</summary>
    public bool IsHeartbeatSupported => CommandVersionCatalog.SupportsFieldDevice(CurrentVersion, 9015);
    public bool IsHandshakeSupported => CommandVersionCatalog.SupportsFieldDevice(CurrentVersion, 1001);
    public string HandshakeStatusText => IsHandshakeSupported
        ? "启动时上传硬件序号 1001"
        : "1001 上传硬件序号仅 2025 支持（当前版本禁用）";

    public string VersionHint
    {
        get
        {
            var hint = IsEncryptionSupported
                ? "2025 版：支持 SM4 加密、1014 密钥更新、用电/工况编码"
                : $"{Flag.Versions.NameOf(CurrentVersion)}：无数据加密（Flag 版本位 {CurrentVersion}）";
            hint += $"；当前版本现场机命令 {CommandVariants.Length} 项";
            if (!IsHeartbeatSupported) hint += "；9015 心跳仅 2025 支持";
            return Is2025OnlySt
                ? hint + "；注意：用电/工况 ST 编码为 2025 新增，老版本不推荐"
                : hint;
        }
    }

    /// <summary>用电/工况 ST 编码为 2025 版新增，老版本不应选用。</summary>
    public bool Is2025OnlySt => !IsEncryptionSupported && CurrentStCode is "44" or "45";

    private string _manualQn = string.Empty;
    public string ManualQn
    {
        get => _manualQn;
        set { _manualQn = value; OnChanged(); RefreshPreview(); }
    }

    private string _manualCn = "2011";
    /// <summary>当前 CN，只由命令变体 setter 写入；界面不再提供独立文本框，保证 CN 与 CP 同步。</summary>
    public string ManualCn
    {
        get => _manualCn;
        private set
        {
            if (_manualCn == value) return;
            _manualCn = value;
            OnChanged();
        }
    }

    private string _manualCp = "DataTime=20261123120000;a01011-Rtd=1.35,a01011-Flag=N";
    // 最近一次由命令模板渲染出的 CP。用于判断切换 ST 时 CP 是否仍为模板状态（未被手工编辑）。
    private string _lastTemplateCp = string.Empty;
    public string ManualCp
    {
        get => _manualCp;
        set
        {
            _manualCp = value;
            OnChanged();
            RefreshPreview();
            OnChanged(nameof(ManualCommandDescription));
            RefreshPointAddedFlags();
        }
    }

    /// <summary>CP 文本变化后同步点位与信息字段下拉的 ✓ 状态（以 CP 为真相源），并刷新插入/移除按钮可用性。</summary>
    private void RefreshPointAddedFlags()
    {
        foreach (var row in MonitoringPoints)
            row.IsAdded = CpContainsPoint(_manualCp, row.Code);
        RefreshInfoFieldFlags();
        (InsertFactorCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RemovePointCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (InsertInfoCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RemoveInfoCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    /// <summary>判断各信息字段编码是否已写入 CP（按 字段名= 精确匹配，避免子串误判）。</summary>
    private void RefreshInfoFieldFlags()
    {
        foreach (var row in FieldInfoOptions)
            row.IsAdded = CpContainsInfo(_manualCp, row.Code);
    }

    /// <summary>
    /// 当前命令的数据区是否被标准固定（如 1014 获取新密钥只有 SKCreateTime）。
    /// 此类命令的 CP 文本框只读，且禁止插入/移除监测点位与信息字段。
    /// </summary>
    public bool IsCpLocked => CurrentVariant?.IsPointInsertionAllowed == false;

    /// <summary>数据区编辑区上方的说明文案，随命令切换即时更新。</summary>
    public string CpEditHint => IsCpLocked
        ? $"命令 {ManualCn} 的数据区由标准固定，不可增删点位/字段；如需自定义请开启下方「允许手动编辑报文」。"
        : "数据区可插入附录 B 监测点位或现场端信息字段。";

    private bool _manualNeedReply = true;
    public bool ManualNeedReply
    {
        get => _manualNeedReply;
        set { _manualNeedReply = value; OnChanged(); RefreshPreview(); }
    }

    private bool _manualFragment;
    public bool ManualFragment
    {
        get => _manualFragment;
        set { _manualFragment = value; OnChanged(); RefreshPreview(); }
    }

    private bool _manualReupload;
    public bool ManualReupload
    {
        get => _manualReupload;
        set { _manualReupload = value; OnChanged(); RefreshPreview(); }
    }

    private bool _autoRefreshQn = true;
    public bool AutoRefreshQn
    {
        get => _autoRefreshQn;
        set { if (_autoRefreshQn == value) return; _autoRefreshQn = value; OnChanged(); RefreshPreview(); }
    }

    public int SelectedCommandIndex
    {
        get => _selectedCommandIndex;
        set
        {
            if (_selectedCommandIndex == value) return;
            _selectedCommandIndex = value;
            if (value >= 0 && value < CommandVariants.Length) ApplyCommandVariant(CommandVariants[value]);
            OnChanged(nameof(SelectedCommandIndex));
            SyncSelectedRowsFromIndexes();
        }
    }

    /// <summary>选择标准命令变体时自动套用附录 C 的固定 CP 字段与 Flag 默认值。</summary>
    private void ApplyCommandVariant(CommandCpVariant variant)
    {
        // 先登记活动变体：ManualCp 的 setter 会回调 RefreshPointAddedFlags，
        // 其中 IsCpLocked 依赖 CurrentVariant，必须用新变体而非上一个命令。
        _activeVariantId = variant.Id;
        ManualCn = variant.Cn.ToString();
        ManualCp = variant.RenderCp(DateTimeOffset.Now, Key, CurrentStCode);
        _lastTemplateCp = _manualCp;
        ManualNeedReply = variant.Flow is not CommandFlow.NotifyOnly and not CommandFlow.Interactive;
        ManualFragment = false;
        Status = variant.Hint;
        OnChanged(nameof(ManualCommandDescription));
        OnChanged(nameof(IsCpLocked));
        OnChanged(nameof(CpEditHint));
        OnChanged(nameof(MonitoringPointTip));
        // 变体切换后按钮可用性须按新的加点能力重算。
        RefreshPointAddedFlags();
        // 系统下拉的 ✓/✗ 标记按新命令的加点能力重算。
        RefreshOptionAvailabilityMarks();
    }

    /// <summary>
    /// 按当前版本重建现场机命令下拉。优先保留同一变体；当前命令在新版本已删除时，
    /// 尝试保留同 CN 的可用变体，否则回退到各版均支持的 2011，避免界面仍选中 9015 等非法命令。
    /// </summary>
    private void RebuildCommandVariantsForVersion()
    {
        var previousId = _activeVariantId;
        var previousCn = int.TryParse(_manualCn, out var cn) ? cn : 2011;
        CommandVariants = [.. CommandCpCatalog.FieldDeviceCommandsForVersion(CurrentVersion)
            .Where(v => v.Cn is not (9011 or 9012 or 9013 or 9014))];

        CommandOptions.Clear();
        foreach (var variant in CommandVariants)
            CommandOptions.Add(new ComboBoxOptionRow(variant.DisplayName));

        var selected = Array.FindIndex(CommandVariants, v => v.Id == previousId);
        var preserved = selected >= 0;
        if (selected < 0 && !string.IsNullOrEmpty(previousId))
        {
            selected = Array.FindIndex(CommandVariants, v => v.Cn == previousCn);
            preserved = selected >= 0;
        }
        if (selected < 0) selected = Array.FindIndex(CommandVariants, v => v.Cn == 2011);
        if (selected < 0 && CommandVariants.Length > 0) selected = 0;

        _selectedCommandIndex = selected;
        if (selected >= 0) ApplyCommandVariant(CommandVariants[selected]);
        OnChanged(nameof(SelectedCommandIndex));
        SyncSelectedRowsFromIndexes();

        if (!string.IsNullOrEmpty(previousId) && !preserved)
            Status = $"{Flag.Versions.NameOf(CurrentVersion)} 不支持原命令 CN={previousCn}，已切换为 CN={ManualCn}";
    }

    /// <summary>
    /// 切换系统 ST 后，若 CP 仍是模板派生状态（最近一次渲染或选择命令后未被手工编辑），
    /// 则按新 ST 类别重新渲染示例点位，保证 CP 与按 ST 过滤的点位下拉框一致。
    /// 手工编辑过的 CP 不覆盖，仅在状态栏提示。
    /// </summary>
    private void ReRenderCurrentCpForSt()
    {
        var variant = CurrentVariant;
        if (variant is null) return;
        if (!string.Equals(_manualCp, _lastTemplateCp, StringComparison.Ordinal))
        {
            Status = $"系统 ST 已切换为 {CurrentStDisplay}；数据区 CP 含手工修改，未自动覆盖（可重新选择命令套用新 ST 点位）";
            return;
        }
        _activeVariantId = variant.Id;
        ManualCp = variant.RenderCp(DateTimeOffset.Now, Key, CurrentStCode);
        _lastTemplateCp = _manualCp;
        Status = CurrentStHasPoints
            ? $"数据区示例点位已按系统 ST={CurrentStCode} 更新，与点位下拉一致"
            : $"系统 ST={CurrentStCode}（附录 B 未定义该系统点位编码）：CP 未套用示例点位，PolId 已留空，请手工填写";
        RefreshPointAddedFlags();
    }

    private string _activeVariantId = string.Empty;

    /// <summary>
    /// 刷新两个下拉的色块与联动标记：
    /// <list type="bullet">
    /// <item><description>命令项：色块=命令自身是否允许插点位；文字标记=该命令在当前系统下能否插点位。</description></item>
    /// <item><description>系统项：色块=系统附录 B 是否定义点位编码；文字标记=该系统在当前命令下能否插点位。</description></item>
    /// </list>
    /// 采用「替换行对象」：ComboBox 顶部收起框（SelectionBoxItem）只在 SelectedItem 引用变化时重渲染，
    /// 只改属性会导致列表更新而顶部停留旧标记。替换后由 SyncSelectedRowsFromIndexes 把选中引用
    /// 指向新对象，既触发顶部重绘又不污染业务索引（SelectedItem 绑定写回的 null 会被 setter 忽略）。
    /// </summary>
    private void RefreshOptionAvailabilityMarks()
    {
        for (var i = 0; i < CommandVariants.Length && i < CommandOptions.Count; i++)
        {
            var variant = CommandVariants[i];
            CommandOptions[i] = new ComboBoxOptionRow(variant.DisplayName)
            {
                HasOwnPoints = variant.IsPointInsertionAllowed,
                Availability = PointInsertionAvailability.ForCommand(variant, CurrentStCode)
            };
        }
        var cmdAllows = CurrentVariant?.IsPointInsertionAllowed ?? false;
        for (var i = 0; i < StCodes.Length && i < StOptions.Count; i++)
        {
            StOptions[i] = new ComboBoxOptionRow($"{StCodes[i]} {StCatalog.DisplayName(StCodes[i])}")
            {
                HasOwnPoints = MonitoringPointCatalog.ForSt(StCodes[i]).Count > 0,
                Availability = PointInsertionAvailability.ForSystem(StCodes[i], cmdAllows)
            };
        }
        SyncSelectedRowsFromIndexes();

        var stSel = int.TryParse(_stIndex, out var si) && si >= 0 && si < StOptions.Count ? StOptions[si] : null;
        var cmdSel = _selectedCommandIndex >= 0 && _selectedCommandIndex < CommandOptions.Count
            ? CommandOptions[_selectedCommandIndex] : null;
        AppLog.Debug("UI", $"下拉点位标记刷新：ST={CurrentStCode}，" +
            $"系统[有编码 {StOptions.Count(r => r.HasOwnPoints)}/{StOptions.Count}]，" +
            $"命令[可插 {CommandOptions.Count(r => r.HasOwnPoints)}/{CommandOptions.Count}]，" +
            $"当前组合可用系统 {StOptions.Count(r => r.IsAvailable)}；" +
            $"选中系统标记={stSel?.MarkText ?? "-"}(色块{stSel?.HasOwnPoints})，" +
            $"选中命令标记={cmdSel?.MarkText ?? "-"}(色块{cmdSel?.HasOwnPoints})");
    }

    /// <summary>按当前 CN 与 CP 内容推断实际命令变体，同 CN 的上下行形式优先取现场机侧。</summary>
    private CommandCpVariant? CurrentVariant
    {
        get
        {
            var cn = int.TryParse(ManualCn, out var c) ? c : -1;
            if (!string.IsNullOrEmpty(_activeVariantId) && CommandCpCatalog.Find(_activeVariantId) is { } active && active.Cn == cn)
                return active;
            if (CommandCpCatalog.FirstFieldDeviceFor(cn, CurrentVersion) is { } fieldDevice) return fieldDevice;
            return cn == 1014 && ManualCp.Contains("NewSK=", StringComparison.OrdinalIgnoreCase)
                ? CommandCpCatalog.Find("1014-down")
                : CommandCpCatalog.FirstFor(cn);
        }
    }

    public string ManualCommandDescription
    {
        get
        {
            var cn = int.TryParse(ManualCn, out var c) ? c : -1;
            var spec = CommandRegistry.Find(cn);
            var variant = CurrentVariant;
            if (spec is null) return "未注册命令（仅支持表 12“现场向上位”命令）";
            var direction = variant?.Direction ?? spec.Direction;
            var directionText = direction switch
            {
                CommandDirection.UpstreamToDevice => "⚠ 上位机下发命令 · 现场机不主动发送",
                CommandDirection.DeviceToUpstream => "现场机上发",
                _ => "双向应答"
            };
            var encryption = spec.RequiresEncryption && IsEncryptionSupported ? "需加密" : "明文";
            var cp = variant?.IsPointInsertionAllowed == false
                ? " · 数据区固定（不可加点）"
                : " · 数据区可增删点位";
            return $"{directionText} · {variant?.Hint ?? spec.Reply.ToString()} · {encryption}{cp}";
        }
    }

    public bool AllowManualEdit
    {
        get => _allowManualEdit;
        set { _allowManualEdit = value; OnChanged(); }
    }

    public string PreviewFrame
    {
        get => _previewFrame;
        set { _previewFrame = value; OnChanged(); }
    }

    public bool IsReportRunning
    {
        get => _isReportRunning;
        private set
        {
            if (_isReportRunning == value) return;
            _isReportRunning = value;
            OnChanged();
            OnChanged(nameof(ReportStatusText));
        }
    }

    /// <summary>界面显示用状态文字（替代裸 True/False）。</summary>
    public string ReportStatusText => !IsReportRunning ? "已停止" :
        _settings.ReportCount > 0 ? $"运行中（{_settings.ReportCount} 次）" : "运行中（持续推送）";

    public string ParseInput
    {
        get => _parseInput;
        set { _parseInput = value; OnChanged(); }
    }

    /// <summary>解析结果的纯文本，供「复制结果」使用。</summary>
    public string ParseResult
    {
        get => _parseResult;
        private set { _parseResult = value; OnChanged(); }
    }

    /// <summary>解析结果的结构化视图，供彩色分行渲染；解析失败时为 null。</summary>
    public LogEntryView? ParseResultView
    {
        get => _parseResultView;
        private set
        {
            _parseResultView = value;
            OnChanged();
            OnChanged(nameof(HasParseResult));
        }
    }
    public bool HasParseResult => _parseResultView is not null;

    /// <summary>解析成功时的 CRC 值（结构化视图不持有该文本）。</summary>
    public string ParseCrcHex
    {
        get => _parseCrcHex;
        private set { _parseCrcHex = value; OnChanged(); }
    }

    /// <summary>解析失败/输入提示文本，单独着色为警示色。</summary>
    public string ParseErrorText
    {
        get => _parseErrorText;
        private set
        {
            _parseErrorText = value;
            OnChanged();
            OnChanged(nameof(HasParseError));
        }
    }
    public bool HasParseError => !string.IsNullOrEmpty(_parseErrorText);

    private async Task CopyParseResultAsync()
    {
        if (string.IsNullOrEmpty(ParseResult)) return;
        try
        {
            await _logExportService.CopyToClipboardAsync(ParseResult);
            Status = "解析结果已复制到剪贴板";
        }
        catch (Exception ex)
        {
            AppLog.Error("UI", "复制解析结果失败", ex);
            Status = "复制解析结果失败：" + ex.Message;
        }
    }

    public string LocalEndPoint { get; private set; } = "—";
    public string RemoteEndPoint { get; private set; } = "未连接";

    private int _faultIndex;
    public int FaultIndex
    {
        get => _faultIndex;
        set { if (_faultIndex == value) return; _faultIndex = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private int _faultProbability = 100;
    public int FaultProbability
    {
        get => _faultProbability;
        set { if (_faultProbability == value) return; _faultProbability = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private bool _suppressAck;
    public bool SuppressAck
    {
        get => _suppressAck;
        set { if (_suppressAck == value) return; _suppressAck = value; OnChanged(); SyncRuntimeSettings(); }
    }
    private bool _dropData;
    public bool DropData
    {
        get => _dropData;
        set { if (_dropData == value) return; _dropData = value; OnChanged(); SyncRuntimeSettings(); }
    }

    /// <summary>简洁模式：卡片只显示帧与业务解析，隐藏协议头与 CP 拆解。</summary>
    public bool SimpleLogView
    {
        get => _simpleLogView;
        set
        {
            if (_simpleLogView == value) return;
            _simpleLogView = value;
            OnChanged();
            RebuildVisibleLogs(); // 切换后按新模式重建卡片显示状态
        }
    }

    /// <summary>新增日志时自动滚动到列表底部。</summary>
    public bool AutoScrollLog
    {
        get => _autoScrollLog;
        set { if (_autoScrollLog == value) return; _autoScrollLog = value; OnChanged(); }
    }

    public string LogFilter
    {
        get => _logFilter;
        set
        {
            if (_logFilter == value) return;
            _logFilter = value;
            OnChanged();
            RebuildVisibleLogs(); // 过滤对已有记录即时生效（I5）
        }
    }

    /// <summary>主题候选项；顺序与 <see cref="AppThemeMode"/> 的数值一一对应，不得随意调整。</summary>
    private static readonly string[] ThemeOptionNames = ["跟随系统", "浅色", "深色"];

    /// <summary>主题候选项（界面下拉数据源）。</summary>
    public IReadOnlyList<string> ThemeOptions => ThemeOptionNames;

    /// <summary>
    /// 主题模式索引：0=跟随系统，1=浅色，2=深色。
    /// 切换后立即生效（动态资源整体重绘），并随其它配置一起延迟写入 settings.json。
    /// </summary>
    public int ThemeModeIndex
    {
        get => _themeModeIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, ThemeOptionNames.Length - 1);
            if (_themeModeIndex == clamped) return;
            _themeModeIndex = clamped;
            ApplyTheme();
            OnChanged();
            OnChanged(nameof(ThemeModeLabel));
        }
    }

    /// <summary>顶部主题按钮上的显示文本。</summary>
    public string ThemeModeLabel => $"外观：{ThemeOptionNames[_themeModeIndex]}";

    /// <summary>把当前主题模式应用到界面；失败时保持原主题，不影响其它功能。</summary>
    private void ApplyTheme()
    {
        try
        {
            var mode = (AppThemeMode)_themeModeIndex;
            _themeService.Apply(mode);
            AppLog.Info("UI", $"切换界面主题：{AppThemeModes.ToId(mode)}");
        }
        catch (Exception ex)
        {
            AppLog.Warn("主题", "应用界面主题失败，保持当前主题", ex);
        }
    }

    private bool MatchesFilter(LogEntry entry) =>
        _logFilter.Length == 0
        || entry.Raw.Contains(_logFilter, StringComparison.OrdinalIgnoreCase)
        || entry.Plain.Contains(_logFilter, StringComparison.OrdinalIgnoreCase)
        || entry.CnName.Contains(_logFilter, StringComparison.OrdinalIgnoreCase)
        || entry.Qn.Contains(_logFilter, StringComparison.OrdinalIgnoreCase);

    private void RebuildVisibleLogs()
    {
        Logs.Clear();
        LogCards.Clear();
        foreach (var entry in _allLogs.Where(MatchesFilter))
        {
            Logs.Add(entry);
            LogCards.Add(_makeCard(entry));
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            _status = value;
            OnChanged();
            if (value.Contains("连接") || value.Contains("监听") || value.Contains("Connected") || value.Contains("Listening"))
                RemoteEndPoint = ModeIndex == 0 ? $"{Host}:{Port}（目标采集器）" : $"{LocalEndPoint}（等待采集器连入）";
            OnChanged(nameof(RemoteEndPoint));
        }
    }

    /// <summary>仅反映连接状态，不被普通操作提示覆盖，供“当前状态”字段显示。</summary>
    public string ConnectionStateText
    {
        get => _connectionStateText;
        private set { if (_connectionStateText == value) return; _connectionStateText = value; OnChanged(); }
    }

    private static string MapConnectionState(ConnectionState state) => state switch
    {
        ConnectionState.Disconnected => "连接已关闭",
        ConnectionState.Connecting => "正在连接...",
        ConnectionState.Connected => "已连接",
        ConnectionState.Listening => "正在监听...",
        ConnectionState.Reconnecting => "重连中...",
        ConnectionState.Failed => "连接失败",
        _ => state.ToString()
    };

    private void OnChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (!_loadingPreferences && name is not null && PersistedPropertyNames.Contains(name))
            SchedulePreferencesSave();
    }

    /// <summary>
    /// 把界面上可在连接中调整的参数即时写入共享 settings（会话实时读取同一引用），
    /// 使故障注入/分包/应答/超时等开关无需断线重连即可生效。
    /// </summary>
    private void SyncRuntimeSettings()
    {
        _settings.FaultKind = (FaultKind)Math.Clamp(FaultIndex, 0, 6);
        _settings.FaultProbabilityPercent = FaultProbability;
        _settings.SuppressAck = SuppressAck;
        _settings.DropData = DropData;
        _settings.DataUploadNeedAck = DataUploadNeedAck;
        _settings.ResponseCp3018 = ResponseCp3018.Trim();
        _settings.ResponseCp3019 = ResponseCp3019.Trim();
        _settings.ResponseCp3020 = ResponseCp3020.Trim();
        _settings.MaxDataSegmentCharacters = EnableAutoFragment
            ? Math.Clamp(int.TryParse(MaxFragmentBytes, out var max) ? max : 1024, 200, 4000)
            : 9999;
        _settings.AckTimeoutMs = Math.Max(1, int.TryParse(TimeoutSeconds, out var t) ? t : 10) * 1000;
        _settings.AckRetryCount = Math.Clamp(int.TryParse(RetryCount, out var rc) ? rc : 3, 0, 10);
        _settings.ReportIntervalSeconds = Math.Max(1, ReportSeconds);
        _settings.ReportCount = Math.Max(0, ReportCount);
        _settings.EnableHandshake = EnableHandshake && IsHandshakeSupported;
    }

    private void ApplySettings()
    {
        _settings.Mode = ModeIndex == 0 ? TransportMode.Client : TransportMode.Server;
        _settings.Host = Host.Trim();
        _settings.Port = int.TryParse(Port, out var p) ? p : 8000;
        _settings.Mn = Mn.Trim();
        _settings.Password = Pw.Trim();
        _settings.St = CurrentStCode;
        _settings.ProtocolVersion = CurrentVersion;
        var configuredKey = IsEncryptionSupported && EnableSm4 ? Key.Trim() : string.Empty;
        _settings.InitialKey = configuredKey;
        _settings.Key = configuredKey;
        _settings.AutoHeartbeat = AutoHeartbeat && IsHeartbeatSupported;
        _settings.HeartbeatSeconds = int.TryParse(HeartbeatSeconds, out var h) ? h : 60;
        SyncRuntimeSettings();
    }

    /// <summary>
    /// MN/PW/ST 变更即时同步到运行中会话的 Station。
    /// 心跳、握手、定时上传都从 Station 取协议头；原先只有连接时才构建一次，
    /// 导致界面改了 MN 后手工发送用新值、后台报文仍用旧值。
    /// </summary>
    private void SyncStationIdentity()
    {
        if (_session is null) return;
        _settings.Mn = Mn.Trim();
        _settings.Password = Pw.Trim();
        _settings.St = CurrentStCode;
        _session.RefreshStation();
    }

    private Station BuildStation()
    {
        // GUI 下定时/召测发包都走「报文参数构造」页注入的工厂，这里只需提供站点身份；
        // 空因子列表供无工厂的 fallback 使用（ValueGenerator.BuildCp 会仅生成 DataTime）。
        return new Station("模拟现场机", _settings.Mn, _settings.Password, _settings.St, [],
            new SamplingConfig(_settings.ReportIntervalSeconds));
    }

    private async Task ConnectAsync()
    {
        try
        {
            AppLog.Info("UI", $"用户点击启动：模式={_settings.Mode}，目标={_settings.Host}:{_settings.Port}");
            ApplySettings();
            if (_session is not null) await _session.StopAsync();

            ITcpTransport transport = _settings.Mode == TransportMode.Client
                ? new TcpClientTransport() : new TcpServerTransport();
            var codec = new PacketCodec();
            _session = new FieldDeviceSession(transport, codec, new SystemClock(), _traceLog,
                new SessionStore(), _settings) { Station = BuildStation() };
            // 会话一创建即切换按钮：启动禁用、断开可用（连接尚未完成也不允许再次点启动）。
            RefreshConnectionCommands();
            // 统一数据源：定时上报复用「报文参数构造」页当前 CN/CP/Flag/ST/MN，
            // 每次 tick 现场读取，用户在界面调整的数据会立即作用于下一次定时发送。
            _session.ReportPacketFactory = seq => BuildReportPacket(seq);
            // 历史数据上传同样复用「报文参数构造」页 CP：上位机召测 2013/2031/2041/2051/2061 时，
            // 生成的上传数据 CP 来自当前 ManualCp，与手工/定时发送保持同一数据源。
            _session.DataUploadCpFactory = cn => NormalizeCp(ManualCp);
            _session.StateChanged += (_, state) =>
            {
                // 传输层在后台线程切换状态；绑定属性的更新必须回到 UI 线程，
                // 否则第一次状态通知就会抛异常，连接循环还没发起 ConnectAsync 就终止。
                Dispatcher.UIThread.Post(() =>
                {
                    Status = state.ToString();
                    ConnectionStateText = MapConnectionState(state);
                    RefreshConnectionCommands(); // 连接中/重连中/失败均保持「只能断开」
                });
            };
            // 1014 下发只更新文本框为设备当前密钥，不重配全局密钥表（ShowDeviceKey 不触发 ConfigureKey），
            // 避免抹掉其它 MN 的独立密钥槽。
            _session.KeyUpdated += (_, newKey) => Dispatcher.UIThread.Post(() =>
            {
                ShowDeviceKey(newKey);
                Status = "已收到 1014 下发新密钥，后续数据报文已切换密钥";
            });
            _session.AutoReportCompleted += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                IsReportRunning = false;
                Status = "定时发送已完成（达到推送次数上限）";
                RefreshReportCommands();
            });
            // 初始状态必须在 StartAsync 之前设置：状态回调现在异步切回 UI 线程，
            // 若在 StartAsync 之后再写一次「正在连接...」会覆盖已经到达的真实状态。
            Status = _settings.Mode == TransportMode.Client ? "正在连接..." : "正在监听...";
            ConnectionStateText = _settings.Mode == TransportMode.Client ? "正在连接..." : "正在监听...";
            await _session.StartAsync();
            // 连接/监听后不自动定时发送，等待用户手动点「开始定时发送」。
            IsReportRunning = false;
            RefreshReportCommands();
            OnChanged(nameof(HeartbeatStatusText));
        }
        catch (Exception ex)
        {
            AppLog.Error("UI", $"启动连接失败：{ex.GetType().Name}: {ex.Message}", ex);
            Status = "启动失败：" + ex.Message;
            ConnectionStateText = "连接失败";
            // 启动失败要把半成品会话清掉，否则按钮会一直停在「只能断开」，无法重新点「启动」。
            if (_session is not null)
            {
                try { await _session.StopAsync(); } catch { /* 清理失败也不阻塞重试 */ }
                _session = null;
            }
            IsReportRunning = false;
            RefreshReportCommands(); // 内含连接按钮刷新
        }
    }

    private async Task DisconnectAsync()
    {
        AppLog.Info("UI", "用户点击断开连接");
        if (_session is null) { Status = "未启动"; ConnectionStateText = "连接已关闭"; return; }
        await _session.StopAsync();
        _session = null;
        IsReportRunning = false;
        RefreshReportCommands();
        OnChanged(nameof(HeartbeatStatusText));
        Status = "已断开";
        ConnectionStateText = "连接已关闭";
        RemoteEndPoint = "未连接";
        OnChanged(nameof(RemoteEndPoint));
    }

    private async Task SendAsync()
    {
        if (_session is null) { Status = "请先连接或监听"; return; }
        try
        {
            AppLog.Info("UI", $"用户点击发送：手工编辑={AllowManualEdit}，CN={ManualCn}，QN={ManualQn}，CP长度={ManualCp.Length}");
            if (AllowManualEdit)
            {
                if (string.IsNullOrWhiteSpace(PreviewFrame)) { Status = "报文内容为空"; return; }
                // 预览文本即标准线路帧（密文为 {0x..} Hex 文本），仅把字面 \r\n 还原为真实 CRLF。
                var frame = StandardFrameDisplay.FromStandardText(PreviewFrame);
                await _session.SendRawFrameAsync(frame);
                Status = "已发送手工原始帧（标准 Hex 文本密文帧）";
                return;
            }

            var autoQn = string.IsNullOrWhiteSpace(ManualQn) || AutoRefreshQn;
            var qn = autoQn ? Qn.Now().Value : ManualQn.Trim();
            var cp = SyncCpDataTimeToQn(NormalizeCp(ManualCp), qn, autoQn);
            var packet = BuildManualPacket(qn, cp);
            await _session.SendManualAsync(packet);
            Status = "已发送手工报文";
        }
        catch (Exception ex)
        {
            AppLog.Error("UI", $"发送报文失败：{ex.GetType().Name}: {ex.Message}", ex);
            Status = "发送失败：" + ex.Message;
        }
    }

    /// <summary>
    /// 定时上报的报文工厂：与手工发送共用同一套「报文参数构造」数据源（CN/CP/Flag/ST/MN）。
    /// 每次 tick 现场读取当前界面值，因此定时运行期间调整数据区即可作用于下一包。
    /// QN 用毫秒时间 + 序号保证唯一，避免与手工发送或相邻周期撞号。
    /// </summary>
    private Packet BuildReportPacket(int sequence)
    {
        var cp = NormalizeCp(ManualCp);
        // QN 保持标准 17 位 yyyyMMddHHmmssfff；序号折算进毫秒段保证唯一，不破坏格式。
        var now = DateTimeOffset.Now;
        var millis = (now.Millisecond + sequence) % 1000;
        var qn = now.ToString("yyyyMMddHHmmss") + millis.ToString("D3");
        return BuildManualPacket(qn, SyncCpDataTimeToQn(cp, qn, autoRefresh: true));
    }

    /// <summary>
    /// 自动刷新 QN 时把 CP 的 DataTime 对齐到同一时间源，避免同一帧里 QN 在跳、DataTime 停在旧时刻。
    /// 手填 QN（autoRefresh=false）时保持 CP 原样，以支持历史数据补传等采样时间与报文时间不同的场景。
    /// 全天/整点类命令的 DataTime 以「0000」结尾时只同步到小时，保留其整点语义。
    /// </summary>
    private static string SyncCpDataTimeToQn(string cp, string qn, bool autoRefresh)
    {
        if (!autoRefresh || string.IsNullOrWhiteSpace(cp) || qn.Length < 14) return cp;
        var stamp = qn[..14];
        var fields = SplitCpFields(cp);
        var changed = false;
        for (var i = 0; i < fields.Count; i++)
        {
            var field = fields[i];
            if (!field.StartsWith("DataTime=", StringComparison.OrdinalIgnoreCase)) continue;
            var oldValue = field["DataTime=".Length..];
            var newValue = oldValue.Length == 14 && oldValue.EndsWith("0000", StringComparison.Ordinal)
                ? stamp[..10] + "0000" // 整点统计类：保留 HH0000 格式
                : stamp;               // 实时类：精确到秒，与 QN 同源
            if (string.Equals(oldValue, newValue, StringComparison.Ordinal)) continue;
            fields[i] = "DataTime=" + newValue;
            changed = true;
        }
        return changed ? string.Join(";", fields) : cp;
    }

    private Packet BuildManualPacket(string qn, string cp)
    {
        var cn = int.TryParse(ManualCn, out var c) ? c : 2011;
        var total = Math.Max(1, int.TryParse(ManualPnum, out var pn) ? pn : 1);
        var index = Math.Clamp(int.TryParse(ManualPno, out var po) ? po : 1, 1, total);
        PnumPno? fragment = ManualFragment ? new PnumPno(total, index) : null;
        return new Packet(
            Flag.Create(version: CurrentVersion, needReply: ManualNeedReply, hasFragment: ManualFragment),
            new Qn(qn),
            // 用 UI 当前 ST（CurrentStCode）而非仅连接时同步的 _settings.St，保证下拉切换即时生效。
            new StCode(cn >= 9000 ? StCode.Platform : CurrentStCode),
            new CnCode(cn),
            new Password(Pw.Trim()), new MnCode(Mn.Trim()), cp,
            fragment: fragment,
            isReupload: ManualReupload);
    }

    private static string NormalizeCp(string cp)
    {
        var value = cp.Trim();
        if (value.StartsWith("CP=&&", StringComparison.Ordinal)) value = value[5..];
        if (value.EndsWith("&&", StringComparison.Ordinal)) value = value[..^2];
        return value;
    }

    private void RefreshPreview()
    {
        try
        {
            // 与 SendAsync 使用同一规则：AutoRefreshQn 开启时忽略手填 QN，始终用当前时间。
            var autoQn = string.IsNullOrWhiteSpace(ManualQn) || AutoRefreshQn;
            var qn = autoQn ? Qn.Now().Value : ManualQn.Trim();
            var packet = BuildManualPacket(qn, SyncCpDataTimeToQn(NormalizeCp(ManualCp), qn, autoQn));
            // 预览始终按标准附录 A.2 的可读形式展示：密文用 {0x..}，长度/CRC 保持明文值。
            // 老版本（2005/2017）标准中没有数据加密，即使勾选 SM4 也按明文预览。
            // 按目标 MN 取密钥，与会话实际加密保持一致（1014 更新只影响该 MN）。
            var key = IsEncryptionSupported && EnableSm4
                ? (_session?.KeyFor(Mn) ?? Key.Trim())
                : null;
            PreviewFrame = StandardFrameDisplay.ToStandardText(packet, key);
        }
        catch (Exception ex)
        {
            PreviewFrame = "预览生成失败：" + ex.Message;
        }
    }

    private void InsertIntoCp(string field)
    {
        ManualCp = string.IsNullOrWhiteSpace(ManualCp) ? field : ManualCp.TrimEnd(',', ';') + ";" + field;
    }

    private static int StIndexOf(string code)
    {
        var index = Array.IndexOf(StCodes, code);
        return index >= 0 ? index : Array.IndexOf(StCodes, StCode.Water);
    }

    private static bool SameCode(string a, string b) =>
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>供独立「编解码字典」窗口查询某编码是否已写入当前 CP（状态✓联动）。</summary>
    public bool IsCodeInCurrentCp(string code) =>
        !string.IsNullOrWhiteSpace(code) && CpContainsPoint(_manualCp, code.Trim());

    /// <summary>把 CP 数据区拆成字段列表（; 和 , 均为合法分隔符，DataTime 等不带点位前缀的字段一并保留）。</summary>
    private static List<string> SplitCpFields(string cp) =>
        cp.Split(';', ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>判断某点位编码是否已出现在 CP 数据区（任一 -后缀 字段命中即可）。</summary>
    private static bool CpContainsPoint(string cp, string code) =>
        SplitCpFields(cp).Any(f => f.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase));

    /// <summary>从 CP 数据区删除某点位的全部字段（Rtd/Avg/Flag 等所有后缀），返回新 CP。</summary>
    private static string RemovePointFromCp(string cp, string code)
    {
        var kept = SplitCpFields(cp)
            .Where(f => !f.StartsWith(code + "-", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return string.Join(";", kept);
    }

    /// <summary>判断某信息字段（如 DataTime、i01001）是否已出现在 CP 数据区（按 字段名= 精确匹配）。</summary>
    private static bool CpContainsInfo(string cp, string code) =>
        SplitCpFields(cp).Any(f => f.StartsWith(code + "=", StringComparison.OrdinalIgnoreCase));

    /// <summary>从 CP 数据区删除某信息字段（精确匹配 字段名=，保留其他字段），返回新 CP。</summary>
    private static string RemoveInfoFromCp(string cp, string code)
    {
        var kept = SplitCpFields(cp)
            .Where(f => !f.StartsWith(code + "=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return string.Join(";", kept);
    }

    private bool CanAddSelectedPoint() =>
        !IsCpLocked && SelectedPoint is not null && !CpContainsPoint(_manualCp, SelectedPoint.Code);

    private bool CanRemoveSelectedPoint() =>
        !IsCpLocked && SelectedPoint is not null && CpContainsPoint(_manualCp, SelectedPoint.Code);

    private void AddSelectedPoint()
    {
        if (IsCpLocked) { Status = $"命令 {ManualCn} 的数据区为标准固定 CP，禁止插入点位"; return; }
        var point = SelectedPoint;
        if (point is null) { Status = "请先选择监测点位"; return; }
        if (CpContainsPoint(_manualCp, point.Code))
        {
            Status = $"点位 {point.Code} 已在 CP 中，未重复插入";
            return;
        }

        var domainPoint = new MonitoringPoint(point.Code, point.Name, point.Unit, point.DataType,
            Enum.Parse<MonitoringPointCategory>(point.Category));
        var baseValue = DefaultBaseValue(domainPoint);

        var digits = DataType.Parse(point.DataType).DecimalDigits;
        var fields = BuildPointFields(point.Code, CurrentVariant?.PointFieldSuffixes, baseValue, digits, DateTimeOffset.Now);
        InsertIntoCp(string.Join(",", fields));
        RebuildMonitoringPoints();
        var names = fields.Select(f => f.Substring(f.IndexOf('-') + 1, f.IndexOf('=') - f.IndexOf('-') - 1));
        Status = $"已添加 {point.Code} {point.Name}（ST={CurrentStCode}）并按命令 {ManualCn} 插入 CP 字段：{string.Join("/", names)}";
    }

    /// <summary>
    /// 按当前命令模板的字段后缀生成点位字段。2051 分钟数据是 Min/Avg/Max/Flag，
    /// 2013 是 SampleTime/Avg/Flag，2031/2061 是 Cou/Avg/Flag，
    /// 2021 设备状态是 RS，2041 运行时间是 RT，2052 噪声是 Data；缺省回退实时 Rtd/Flag。
    /// </summary>
    private static IReadOnlyList<string> BuildPointFields(
        string code, IReadOnlyList<string>? suffixes, double baseValue, int digits, DateTimeOffset now)
    {
        var list = suffixes is { Count: > 0 } ? suffixes : ["Rtd", "Flag"];
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string Num(double v) => Math.Round(v, digits).ToString("F" + digits, culture);

        var fields = new List<string>(list.Count);
        foreach (var suffix in list)
        {
            var text = suffix.ToUpperInvariant() switch
            {
                "FLAG" => "N",
                "SAMPLETIME" => now.ToString("yyyyMMddHHmmss"),
                "MIN" => Num(baseValue * 0.96),
                "MAX" => Num(baseValue * 1.04),
                "COU" => Num(baseValue * 60),
                "RS" => baseValue >= 1 ? "1" : "0",     // 设备运行状态：0=停止 1=运行
                "RT" => Num(Math.Max(0.1, baseValue)),  // 设备运行时间（小时）
                "RESULTTYPE" => "1",                     // 标样核查结果类型：1=合格
                _ => Num(baseValue)
            };
            fields.Add($"{code}-{suffix}={text}");
        }
        return fields;
    }

    private void RemoveSelectedPoint()
    {
        if (IsCpLocked) { Status = $"命令 {ManualCn} 的数据区为标准固定 CP，禁止移除点位"; return; }
        var point = SelectedPoint;
        if (point is null) { Status = "请先选择监测点位"; return; }
        if (!CpContainsPoint(_manualCp, point.Code))
        {
            Status = $"点位 {point.Code} 不在 CP 中";
            return;
        }

        ManualCp = RemovePointFromCp(_manualCp, point.Code);
        RebuildMonitoringPoints();
        Status = $"已从 CP 移除 {point.Code}";
    }

    private bool CanInsertSelectedInfo() =>
        !IsCpLocked && !string.IsNullOrEmpty(SelectedInfoField) && !CpContainsInfo(_manualCp, SelectedInfoField);

    private bool CanRemoveSelectedInfo() =>
        !IsCpLocked && !string.IsNullOrEmpty(SelectedInfoField) && CpContainsInfo(_manualCp, SelectedInfoField);

    private void InsertSelectedInfo()
    {
        if (IsCpLocked) { Status = $"命令 {ManualCn} 的数据区为标准固定 CP，禁止插入字段"; return; }
        var code = SelectedInfoField; // InfoFieldRow.Code
        if (string.IsNullOrEmpty(code)) { Status = "请先选择信息字段"; return; }
        if (CpContainsInfo(_manualCp, code))
        {
            Status = $"信息字段 {code} 已在 CP 中，未重复插入";
            return;
        }
        var value = code is "DataTime" or "SystemTime"
            ? DateTime.Now.ToString("yyyyMMddHHmmss")
            : code.StartsWith('i') ? "0" : string.Empty;
        InsertIntoCp($"{code}={value}");
        Status = $"已插入信息字段 {code}，值可手工修改";
    }

    private void RemoveSelectedInfo()
    {
        if (IsCpLocked) { Status = $"命令 {ManualCn} 的数据区为标准固定 CP，禁止移除字段"; return; }
        var code = SelectedInfoField;
        if (string.IsNullOrEmpty(code)) { Status = "请先选择信息字段"; return; }
        if (!CpContainsInfo(_manualCp, code))
        {
            Status = $"信息字段 {code} 不在 CP 中";
            return;
        }
        ManualCp = RemoveInfoFromCp(_manualCp, code);
        Status = $"已从 CP 移除信息字段 {code}";
    }

    private static double DefaultBaseValue(MonitoringPoint point)
    {
        var text = point.Name + " " + point.Unit;
        if (text.Contains("pH", StringComparison.OrdinalIgnoreCase)) return 7.2;
        if (text.Contains("温度", StringComparison.Ordinal) || point.Unit.Contains("℃", StringComparison.Ordinal)) return 25;
        if (point.Unit == "V") return 220;
        if (point.Unit == "A") return 5;
        if (point.Unit.Contains("kPa", StringComparison.Ordinal) || point.Unit.Contains("Pa", StringComparison.Ordinal)) return 101;
        if (point.Unit.Contains("kW", StringComparison.Ordinal)) return 50;
        if (point.Unit.Contains("L/s", StringComparison.Ordinal) || point.Unit.Contains("m3/h", StringComparison.Ordinal)
            || point.Unit.Contains("m3/s", StringComparison.Ordinal)) return 10;
        if (point.Unit is "%" or "无量纲") return 50;
        if (point.DataType.StartsWith('C') || point.DataType.StartsWith('S')) return 0;
        return 1;
    }

    private void RebuildMonitoringPoints()
    {
        var selectedCode = SelectedPoint?.Code;
        MonitoringPoints.Clear();
        // 搜索过滤由 AutoCompleteBox 内部完成，这里只按 ST 全量构建。
        var points = MonitoringPointCatalog.ForSt(CurrentStCode);
        foreach (var point in points)
        {
            MonitoringPoints.Add(new MonitoringPointRow
            {
                Code = point.Code,
                Name = point.Name,
                Unit = point.Unit,
                DataType = point.DataType,
                Category = point.Category.ToString(),
                IsAdded = CpContainsPoint(_manualCp, point.Code)
            });
        }

        var index = -1;
        if (selectedCode is not null)
        {
            for (var i = 0; i < MonitoringPoints.Count; i++)
            {
                if (!SameCode(MonitoringPoints[i].Code, selectedCode)) continue;
                index = i;
                break;
            }
        }
        if (index < 0 && MonitoringPoints.Count > 0) index = 0;
        _selectedPointIndex = index;
        OnChanged(nameof(SelectedPointIndex));
        OnChanged(nameof(SelectedPointRow));
        OnChanged(nameof(SelectedPoint));
        OnChanged(nameof(SelectedPointDisplay));
        OnChanged(nameof(FilteredMonitoringPoints));
        (InsertFactorCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (RemovePointCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    // 连接/断开互斥：会话未创建时只能「启动」，会话存在（含连接中/重连中）时只能「断开」。
    // 与 SendAsync/SetReport 里用 _session is null 判断"是否已启动"的口径保持一致。
    private bool CanConnect() => _session is null;
    private bool CanDisconnect() => _session is not null;

    private void RefreshConnectionCommands()
    {
        (ConnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (DisconnectCommand as RelayCommand)?.RaiseCanExecuteChanged();
        OnChanged(nameof(HeartbeatStatusText));
        OnChanged(nameof(RemoteEndPoint));
    }

    private bool CanStartReport() => _session is not null && !IsReportRunning;
    private bool CanStopReport() => IsReportRunning;

    private void RefreshReportCommands()
    {
        (StartReportCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StopReportCommand as RelayCommand)?.RaiseCanExecuteChanged();
        OnChanged(nameof(ReportStatusText));
        RefreshConnectionCommands();
    }

    private void SetReport(bool enabled)
    {
        if (_session is null) { Status = "请先连接或监听"; return; }
        if (enabled == IsReportRunning) return;
        // 每次启动都重新应用设置（间隔/次数可能在停止期间被修改）。
        ApplySettings();
        _session.SetAutoReport(enabled);
        IsReportRunning = enabled;
        RefreshReportCommands();
        var count = _settings.ReportCount > 0 ? $"，共 {_settings.ReportCount} 次" : "（持续推送）";
        Status = enabled ? $"定时发送已启动{count}" : "定时发送已停止";
    }

    private static string? TryReadMnFromText(string text)
    {
        var i = text.IndexOf(";MN=", StringComparison.Ordinal);
        if (i < 0) return null;
        var start = i + 4;
        var end = text.IndexOf(';', start);
        var token = end < 0 ? text[start..] : text[start..end];
        return token.Trim() is { Length: > 0 } mn ? mn : null;
    }

    private void ParseFrame()
    {
        // 每次解析先清掉上一次的结果，避免失败时仍显示旧的彩色结构。
        ParseResultView = null;
        ParseErrorText = string.Empty;
        ParseCrcHex = string.Empty;
        try
        {
            var text = ParseInput.Trim();
            if (text.Length == 0)
            {
                ParseErrorText = "请先粘贴报文。";
                ParseResult = ParseErrorText;
                return;
            }
            var start = text.IndexOf("##", StringComparison.Ordinal);
            if (start < 0)
            {
                ParseErrorText = "未找到 ## 包头。";
                ParseResult = ParseErrorText;
                return;
            }
            var frameText = text[start..].Trim();
            // 标准 {0x..} Hex 文本密文帧原样解析，仅把字面 \r\n 还原为真实 CRLF。
            var frame = StandardFrameDisplay.FromStandardText(frameText);
            var codec = new PacketCodec();
            // 按被解析帧自身的 MN 取密钥，避免不同 MN 的密钥更新相互干扰。
            var frameMn = TryReadMnFromText(frameText) ?? Mn.Trim();
            var key = IsEncryptionSupported && EnableSm4
                ? (_session?.KeyFor(frameMn) ?? Key.Trim())
                : null;
            var packet = codec.Decode(frame, key);
            var spec = CommandRegistry.Find(packet.Cn.Value);

            // 与「通信收发日志」卡片复用同一套结构化解析，保证两边字段命名与分组格式一致。
            var entry = new LogEntry(
                DateTimeOffset.Now, LogDirection.Info, packet.Cn.Value,
                spec?.Name ?? "未注册", packet.Qn.Value,
                frameText, packet.BuildPlainDataSegment(), true,
                packet.Fragment is { } f ? $"PNUM={f.Total}, PNO={f.Index}" : null,
                packet.IsReupload ? "RF=1" : null);
            ParseResultView = new LogEntryView(entry);
            ParseCrcHex = packet.CrcHex;
            ParseResult = ParseResultView.BuildParseResultText(packet.CrcHex);
        }
        catch (Exception ex)
        {
            ParseErrorText = "解析失败：" + ex.Message;
            ParseResult = ParseErrorText;
        }
    }

    private void UpdateLocalEndPoint()
    {
        try
        {
            var address = Dns.GetHostEntry(Dns.GetHostName()).AddressList
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
            LocalEndPoint = address is null ? "127.0.0.1" : address.ToString();
            if (ModeIndex == 1) LocalEndPoint += ":" + Port;
            OnChanged(nameof(LocalEndPoint));
        }
        catch { LocalEndPoint = "127.0.0.1"; }
    }

    /// <summary>按当前可见（已过滤）日志构建纯文本，导出与复制共用同一份内容。</summary>
    private string BuildLogText()
    {
        var sb = new StringBuilder();
        foreach (var e in Logs)
            sb.AppendLine($"{e.Time:yyyy-MM-dd HH:mm:ss.fff}\t{e.Direction}\tCN={e.Cn}\t{e.CnName}\tQN={e.Qn}\t{e.Raw}\t{e.Plain}\t{e.Injection}");
        return sb.ToString();
    }

    private async Task ExportLogAsync()
    {
        var dir = await _logExportService.PickDirectoryAsync(LogDir);
        if (string.IsNullOrWhiteSpace(dir)) return; // 用户取消

        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"export-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(path, BuildLogText());
            Status = "日志已导出：" + path;
        }
        catch (Exception ex)
        {
            AppLog.Error("UI", "日志导出失败", ex);
            Status = "日志导出失败：" + ex.Message;
        }
    }

    private async Task CopyLogAsync()
    {
        try
        {
            await _logExportService.CopyToClipboardAsync(BuildLogText());
            Status = $"日志已复制到剪贴板：{Logs.Count} 条";
        }
        catch (Exception ex)
        {
            Status = "日志复制失败：" + ex.Message;
        }
    }

    private async void CopySingleLog(LogEntryView? card)
    {
        if (card is null) return;
        try
        {
            await _logExportService.CopyToClipboardAsync(card.CopyText);
            Status = "本条日志已复制到剪贴板";
        }
        catch (Exception ex)
        {
            Status = "日志复制失败：" + ex.Message;
        }
    }
}

internal sealed class RelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool> _canExecute;

    public RelayCommand(Action execute, Func<object?, bool>? canExecute = null)
        : this(_ => { execute(); return Task.CompletedTask; }, canExecute) { }
    public RelayCommand(Func<Task> execute, Func<object?, bool>? canExecute = null)
        : this(_ => execute(), canExecute) { }
    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
        : this(p => { execute(p); return Task.CompletedTask; }, canExecute) { }
    public RelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute ?? (_ => true);
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    public async void Execute(object? parameter) => await _execute(parameter);
}
