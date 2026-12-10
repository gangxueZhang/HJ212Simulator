using System.Collections.ObjectModel;
using System.ComponentModel;
using HJ212.Domain.Protocol;
using HJ212.Domain.Simulation;

namespace HJ212.Presentation.Avalonia.ViewModels;

/// <summary>独立「编解码字典」窗口的表格行：统一承载各字典表的显示列。</summary>
public sealed class DictionaryRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Status { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string OriginalCode { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Extra { get; init; } = string.Empty;

    private bool _isAdded;
    /// <summary>该编码是否已写入「报文参数构造」页当前 CP。</summary>
    public bool IsAdded
    {
        get => _isAdded;
        set
        {
            if (_isAdded == value) return;
            _isAdded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAdded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public string StatusText => IsAdded ? "✓ 已在 CP" : string.Empty;
}

/// <summary>独立编解码字典窗口的 ViewModel，支持三版标准独立查阅。</summary>
public sealed class DictionaryWindowViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly MainWindowViewModel _main;
    private readonly List<DictionaryRow> _allRows = [];

    public DictionaryWindowViewModel(MainWindowViewModel main)
    {
        _main = main;
        _versionIndex = main.CurrentVersion switch
        {
            Flag.Version2005 => 0,
            Flag.Version2017 => 1,
            _ => 2
        };
        RebuildSystems(main.CurrentStCode);
        Rebuild();
    }

    public string[] VersionOptions { get; } = ["HJ/T 212—2005", "HJ 212—2017", "HJ 212—2025"];
    public string[] StOptions { get; private set; } = [];
    public string[] StCodes { get; private set; } = [];
    public string[] DictionaryKinds { get; } =
        ["监测参数（按系统 ST）", "全部参数编码", "现场端信息编码",
         "字段对照表", "命令编码表", "运行参数上传要求"];

    public ObservableCollection<DictionaryRow> Rows { get; } = [];

    private DictionaryVersionSet CurrentSet => DictionaryCatalogs.ForVersion(CurrentVersion);
    public int CurrentVersion => _versionIndex switch
    {
        0 => Flag.Version2005,
        1 => Flag.Version2017,
        _ => Flag.Version2025
    };

    private int _versionIndex;
    /// <summary>字典自己的查阅版本；不会反写报文构造页或运行中会话。</summary>
    public int VersionIndex
    {
        get => _versionIndex;
        set
        {
            if (_versionIndex == value || value < 0 || value >= VersionOptions.Length) return;
            _versionIndex = value;
            OnChanged();
            OnChanged(nameof(WindowTitle));
            OnChanged(nameof(HeaderText));
            OnChanged(nameof(SourceText));
            RebuildSystems(CurrentStCode);
            Rebuild();
        }
    }

    public string WindowTitle => $"{CurrentSet.VersionName} 编解码字典";
    public string HeaderText => $"{CurrentSet.VersionName} 标准字段、命令与监测参数编码查阅";
    public string SourceText => CurrentSet.Source;

    private int _stIndex;
    public int StIndex
    {
        get => _stIndex;
        set
        {
            if (_stIndex == value) return;
            _stIndex = value;
            OnChanged();
            OnChanged(nameof(CurrentStDisplay));
            Rebuild();
        }
    }

    public string CurrentStCode => StIndex >= 0 && StIndex < StCodes.Length
        ? StCodes[StIndex] : string.Empty;

    public string CurrentStDisplay => StIndex >= 0 && StIndex < StOptions.Length
        ? StOptions[StIndex] : string.Empty;

    private int _kindIndex;
    public int KindIndex
    {
        get => _kindIndex;
        set
        {
            if (_kindIndex == value) return;
            _kindIndex = value;
            OnChanged();
            OnChanged(nameof(ShowCodeColumns));
            OnChanged(nameof(ShowStSelector));
            Rebuild();
        }
    }

    /// <summary>字段对照/命令表不以编码为主键，隐藏编码相关列。</summary>
    public bool ShowCodeColumns => KindIndex is 0 or 1 or 2;
    public bool ShowStSelector => KindIndex == 0;

    private string _search = string.Empty;
    public string Search
    {
        get => _search;
        set
        {
            if (_search == value) return;
            _search = value ?? string.Empty;
            OnChanged();
            ApplyFilter();
        }
    }

    private void RebuildSystems(string? preferredCode)
    {
        StCodes = CurrentSet.Systems.Select(s => s.Code).ToArray();
        StOptions = CurrentSet.Systems.Select(s => $"{s.Code} {s.Name}").ToArray();
        _stIndex = Array.IndexOf(StCodes, preferredCode ?? string.Empty);
        if (_stIndex < 0) _stIndex = 0;
        OnChanged(nameof(StCodes));
        OnChanged(nameof(StOptions));
        OnChanged(nameof(StIndex));
        OnChanged(nameof(CurrentStDisplay));
    }

    /// <summary>重建当前版本 + 字典类别 + 系统 ST 下的全量行（再经搜索过滤）。</summary>
    public void Rebuild()
    {
        _allRows.Clear();
        var set = CurrentSet;

        switch (KindIndex)
        {
            case 0: // 监测参数（按系统 ST）
                foreach (var p in set.ParametersBySt(CurrentStCode))
                    _allRows.Add(ParamRow(p));
                break;
            case 1: // 全部参数编码
                foreach (var p in set.Parameters)
                    _allRows.Add(ParamRow(p));
                break;
            case 2: // 现场端信息编码
                foreach (var p in set.InfoFields)
                    _allRows.Add(new DictionaryRow
                    {
                        Code = p.Code, Name = p.Name, Category = p.Category,
                        DataType = p.DataType, Unit = p.Unit, Extra = p.Note,
                        IsAdded = _main.IsCodeInCurrentCp(p.Code)
                    });
                break;
            case 3: // 字段对照表
                foreach (var f in set.Fields)
                    _allRows.Add(new DictionaryRow
                    {
                        Code = f.Field, Name = f.Description, Category = f.Charset,
                        DataType = f.Width, Extra = f.Note
                    });
                break;
            case 4: // 命令编码表
                foreach (var c in set.Commands)
                    _allRows.Add(new DictionaryRow
                    {
                        Code = string.Join(" / ", c.Codes.Split(',', StringSplitOptions.RemoveEmptyEntries)),
                        Name = c.Name, Category = c.CommandType, Extra = c.Description
                    });
                break;
            case 5: // 运行参数上传要求
                foreach (var u in set.UploadRequirements)
                    _allRows.Add(new DictionaryRow
                    {
                        Code = u.Code, Name = u.Monitor, Category = u.Category,
                        Unit = u.Unit, Extra = $"频次：{u.Frequency}" +
                            (string.IsNullOrEmpty(u.Note) ? string.Empty : $"；{u.Note}")
                    });
                break;
        }

        if (_allRows.Count == 0)
        {
            _allRows.Add(new DictionaryRow
            {
                Name = KindIndex is 2 or 5
                    ? $"{set.VersionName} 未定义此字典类别"
                    : "当前版本与系统 ST 下无对应编码",
                Category = "不适用",
                Extra = set.Source
            });
        }
        ApplyFilter();
    }

    private static DictionaryRow ParamRow(DictionaryEntry p) => new()
    {
        Code = p.Code, Name = p.Name, OriginalCode = p.OriginalCode,
        Unit = p.Unit, DataType = p.DataType, Category = p.Category, Extra = p.Note
    };

    private void ApplyFilter()
    {
        Rows.Clear();
        var keyword = _search.Trim();
        // 状态联动：以当前 CP 为真相源，逐行标记（Rebuild 后需重新计算）。
        foreach (var r in _allRows)
        {
            if (ShowCodeColumns && r.Code.Length > 0)
                r.IsAdded = _main.IsCodeInCurrentCp(r.Code);
            if (keyword.Length == 0 ||
                r.Code.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.OriginalCode.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.Category.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.Unit.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.Extra.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                Rows.Add(r);
        }
    }

    /// <summary>报文构造页 CP 变化后调用，刷新✓状态。</summary>
    public void RefreshAddedFlags() => ApplyFilter();

    private void OnChanged(string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name ?? string.Empty));
}
