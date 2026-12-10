using Avalonia;
using Avalonia.Styling;

namespace HJ212.Presentation.Avalonia.Services;

/// <summary>
/// 界面主题模式。数值与界面下拉索引一一对应，切换时不得改变顺序。
/// </summary>
public enum AppThemeMode
{
    /// <summary>跟随系统（Windows 浅色/深色设置）。</summary>
    System = 0,

    /// <summary>强制浅色。</summary>
    Light = 1,

    /// <summary>强制深色。</summary>
    Dark = 2
}

/// <summary>主题模式与持久化标识之间的互转，避免各处硬编码字符串。</summary>
public static class AppThemeModes
{
    /// <summary>主题在配置文件中的稳定标识。</summary>
    public static string ToId(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "Light",
        AppThemeMode.Dark => "Dark",
        _ => "System"
    };

    /// <summary>
    /// 从配置标识解析主题模式；标识缺失或无法识别时回退为“跟随系统”，
    /// 保证旧配置文件与损坏字段都不会导致启动失败。
    /// </summary>
    public static AppThemeMode FromId(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "light" => AppThemeMode.Light,
        "dark" => AppThemeMode.Dark,
        _ => AppThemeMode.System
    };
}

/// <summary>
/// 主题应用抽象。界面只依赖本接口，便于单元测试替换为假实现，
/// 也避免把 Avalonia 控件细节扩散到业务层。
/// </summary>
public interface IThemeService
{
    /// <summary>当前已应用的主题模式。</summary>
    AppThemeMode Current { get; }

    /// <summary>应用指定主题；实现必须保证失败不抛出到调用方。</summary>
    void Apply(AppThemeMode mode);
}

/// <summary>
/// 基于 Avalonia 应用级 RequestedThemeVariant 的主题实现。
/// 主题作用于整个应用，字典窗口、诊断日志窗口等子窗口随主窗口同步变化。
/// </summary>
public sealed class AvaloniaThemeService : IThemeService
{
    public AppThemeMode Current { get; private set; } = AppThemeMode.System;

    public void Apply(AppThemeMode mode)
    {
        Current = mode;
        // 本工程存在 HJ212.Application 命名空间，必须全限定引用 Avalonia 的 Application。
        var app = global::Avalonia.Application.Current;
        // 单元测试等无应用实例的场景下静默跳过，不影响启动与业务逻辑。
        if (app is null) return;
        app.RequestedThemeVariant = mode switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }
}
