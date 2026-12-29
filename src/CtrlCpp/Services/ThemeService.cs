using System.Runtime.InteropServices;
using System.Windows;
using CtrlCpp.Interop;
using Wpf.Ui.Appearance;
using static CtrlCpp.Interop.NativeConstants;
using static CtrlCpp.Interop.NativeMethods;

namespace CtrlCpp.Services;

/// <summary>WPF-UI 主题、配色字典与 DWM 效果调用集中在此（Win10 兼容守卫）。</summary>
public static class ThemeService
{
    /// <summary>当前是否为暗色主题。</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>主题切换后触发（已在 UI 线程）。</summary>
    public static event Action? ThemeChanged;

    /// <summary>按系统当前的浅色/深色设置应用主题。</summary>
    public static void ApplySystemTheme() =>
        Apply(IsSystemDark() ? ApplicationTheme.Dark : ApplicationTheme.Light);

    public static void Apply(ApplicationTheme theme)
    {
        var dark = theme == ApplicationTheme.Dark;
        try
        {
            ApplicationThemeManager.Apply(theme, Wpf.Ui.Controls.WindowBackdropType.None);
        }
        catch (Exception ex) { LogService.LogEx("应用主题失败", ex); }
        SwapPalette(dark);
        IsDark = dark;
        LogService.Log(dark ? "已切换到暗色主题" : "已切换到浅色主题");
        ThemeChanged?.Invoke();
    }

    /// <summary>读取系统"应用模式"：AppsUseLightTheme 为 1 表示浅色，0 或缺失按暗色处理。</summary>
    public static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
        }
        catch (Exception ex)
        {
            LogService.LogEx("读取系统主题失败，按暗色处理", ex);
            return true;
        }
    }

    /// <summary>监听系统主题变化并自动跟随。</summary>
    public static void StartWatching() =>
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

    public static void StopWatching() =>
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

    private static void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            var wantDark = IsSystemDark();
            if (wantDark != IsDark) Apply(wantDark ? ApplicationTheme.Dark : ApplicationTheme.Light);
        });
    }

    /// <summary>替换应用资源里的调色板字典（暗色/浅色键名一致，DynamicResource 引用会自动刷新）。</summary>
    private static void SwapPalette(bool dark)
    {
        var dicts = Application.Current.Resources.MergedDictionaries;
        for (var i = dicts.Count - 1; i >= 0; i--)
        {
            var src = dicts[i].Source?.OriginalString;
            if (src != null && src.Contains("Themes/Palette.", StringComparison.OrdinalIgnoreCase))
                dicts.RemoveAt(i);
        }
        dicts.Add(new ResourceDictionary
        {
            Source = new Uri(
                $"pack://application:,,,/Themes/Palette.{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute),
        });
    }

    /// <summary>窗口标题栏暗色（Win10 1809 前 DWM 属性不存在，静默忽略）。</summary>
    public static void ApplyDarkTitleBar(IntPtr hwnd, bool enabled)
    {
        try
        {
            var v = enabled ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, 4) != 0)
                _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref v, 4);
        }
        catch { /* Win10 老版本忽略 */ }
    }

    /// <summary>窗口圆角，仅 Win11 (build ≥ 22000)。</summary>
    public static void ApplyRoundedCorners(IntPtr hwnd)
    {
        if (Environment.OSVersion.Version.Build < 22000) return;
        try
        {
            var v = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref v, 4);
        }
        catch { /* 忽略 */ }
    }
}
