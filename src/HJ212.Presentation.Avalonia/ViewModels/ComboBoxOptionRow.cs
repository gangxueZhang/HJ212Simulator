using System.ComponentModel;
using HJ212.Domain.Commands;

namespace HJ212.Presentation.Avalonia.ViewModels;

/// <summary>
/// 系统/命令下拉的一行：名称 + 两种独立信息。
/// <list type="bullet">
/// <item><description>HasOwnPoints：自身固有属性（系统附录 B 是否定义点位 / 命令是否允许插点位），UI 以淡绿色块表示。</description></item>
/// <item><description>Availability：与对侧选择的组合可用性，UI 以文字标记表示。</description></item>
/// </list>
/// 两者分开呈现，用户可同时看出「哪些系统/命令本身有点位」和「当前组合能不能插」。
/// </summary>
public sealed class ComboBoxOptionRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>选项显示文本（系统名或命令名）。</summary>
    public string Text { get; }

    public ComboBoxOptionRow(string text)
    {
        Text = text;
    }

    private bool _hasOwnPoints;
    /// <summary>自身是否具位点位能力（色块依据）。</summary>
    public bool HasOwnPoints
    {
        get => _hasOwnPoints;
        set
        {
            if (_hasOwnPoints == value) return;
            _hasOwnPoints = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasOwnPoints)));
        }
    }

    private PointAvailability _availability;
    /// <summary>当前组合的可用性（文字标记依据）。</summary>
    public PointAvailability Availability
    {
        get => _availability;
        set
        {
            if (_availability == value) return;
            _availability = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Availability)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAvailable)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCommandFixedCp)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSystemNoPoints)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkText)));
        }
    }

    public bool IsAvailable => Availability == PointAvailability.Available;
    public bool IsCommandFixedCp => Availability == PointAvailability.CommandFixedCp;
    public bool IsSystemNoPoints => Availability == PointAvailability.SystemNoPoints;

    /// <summary>组合可用性文字标记。</summary>
    public string MarkText => Availability switch
    {
        PointAvailability.Available => "✓可插点位",
        PointAvailability.CommandFixedCp => "✗固定CP",
        _ => "✗无点位"
    };
}
