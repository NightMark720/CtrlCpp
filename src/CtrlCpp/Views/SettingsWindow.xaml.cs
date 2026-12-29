using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CtrlCpp.Models;
using CtrlCpp.Services;
using CtrlCpp.ViewModels;

namespace CtrlCpp.Views;

public partial class SettingsWindow : Wpf.Ui.Controls.FluentWindow
{
    public sealed record ExcludedRow(string ExeName, string Display);

    private readonly ObservableCollection<ExcludedRow> _excluded = new();
    private readonly ObservableCollection<string> _keywords = new();
    private bool _loaded;
    private bool _hotkeyRecording;
    private bool _updateBusy;
    private UpdateRelease? _latestUpdate;

    public SettingsWindow()
    {
        InitializeComponent();
        ExcludedList.ItemsSource = _excluded;
        KeywordList.ItemsSource = _keywords;
        Loaded += OnLoaded;
        AppServices.HistoryChanged += OnHistoryChanged;
        Closed += (_, _) =>
        {
            AppServices.HistoryChanged -= OnHistoryChanged;
            KeyboardHookService.Suspended = false;
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        var s = AppServices.Settings.Settings;
        AutoStartToggle.IsChecked = s.StartWithWindows;
        RetentionBox.Text = s.RetentionDays.ToString();
        CacheLimitBox.Text = s.CacheLimitMB.ToString();
        ShowHotkey();
        foreach (var exe in s.ExcludedApps) _excluded.Add(new ExcludedRow(exe, exe));
        foreach (var kw in s.ExcludedKeywords) _keywords.Add(kw);
        VersionRun.Text = $"CtrlC++ v{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"}";
        RefreshUsage();
    }

    private void ShowHotkey()
    {
        var s = AppServices.Settings.Settings;
        HotkeyBox.Text = HotkeyFormat.ToString((HotkeyMods)s.HotkeyMods, s.HotkeyVk);
    }

    private void OnHistoryChanged() =>
        Dispatcher.BeginInvoke(RefreshUsage);

    private void RefreshUsage()
    {
        try
        {
            var sum = AppServices.Store.SumSize();
            var limitBytes = (long)AppServices.Settings.Settings.CacheLimitMB * 1024 * 1024;
            UsageText.Text = $"当前缓存：{FormatUtil.FormatSize(sum)} / {AppServices.Settings.Settings.CacheLimitMB} MB";
            UsageBar.Value = limitBytes > 0 ? Math.Min(1.0, (double)sum / limitBytes) : 0;
        }
        catch (Exception ex) { LogService.LogEx("刷新缓存用量失败", ex); }
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        var enabled = AutoStartToggle.IsChecked == true;
        AppServices.Settings.Settings.StartWithWindows = enabled;
        try { AutostartService.SetEnabled(enabled); }
        catch (Exception ex) { LogService.LogEx("设置开机自启失败", ex); }
        AppServices.Settings.Save();
    }

    private void OnNumberCommitted(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        var s = AppServices.Settings.Settings;
        if (sender == RetentionBox && int.TryParse(RetentionBox.Text, out var days))
        {
            days = Math.Clamp(days, 1, 30);
            if (days != s.RetentionDays)
            {
                s.RetentionDays = days;
                RetentionBox.Text = days.ToString();
                AppServices.Settings.Save();
                AppServices.Cleanup.RunAll();
            }
        }
        else if (sender == CacheLimitBox && int.TryParse(CacheLimitBox.Text, out var mb))
        {
            mb = Math.Clamp(mb, 256, 20480);
            if (mb != s.CacheLimitMB)
            {
                s.CacheLimitMB = mb;
                CacheLimitBox.Text = mb.ToString();
                AppServices.Settings.Save();
                AppServices.Cleanup.RunAll();
                RefreshUsage();
            }
        }
    }

    private async void OnAddExcluded(object sender, RoutedEventArgs e)
    {
        var dlg = new ExcludedAppPickerDialog { Owner = this };
        if (dlg.ShowDialog() == true && !string.IsNullOrEmpty(dlg.SelectedExe))
        {
            var exe = dlg.SelectedExe.ToLowerInvariant();
            var s = AppServices.Settings.Settings;
            if (s.ExcludedApps.Contains(exe)) return;
            // 整表替换（读取线程会并发遍历列表，不能原地 Add）
            s.ExcludedApps = s.ExcludedApps.Append(exe).ToList();
            _excluded.Add(new ExcludedRow(exe, exe));
            AppServices.Settings.Save();
            LogService.Log($"已排除应用：{exe}");
        }
        await Task.CompletedTask;
    }

    private void OnRemoveExcluded(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ExcludedRow row) return;
        var s = AppServices.Settings.Settings;
        if (!s.ExcludedApps.Contains(row.ExeName)) return;
        // 整表替换（读取线程会并发遍历列表，不能原地 Remove）
        s.ExcludedApps = s.ExcludedApps.Where(x => x != row.ExeName).ToList();
        var listRow = _excluded.FirstOrDefault(r => r.ExeName == row.ExeName);
        if (listRow != null) _excluded.Remove(listRow);
        AppServices.Settings.Save();
        LogService.Log($"已取消排除：{row.ExeName}");
    }

    private void OnKeywordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        AddKeyword();
    }

    private void OnAddKeyword(object sender, RoutedEventArgs e) => AddKeyword();

    private void AddKeyword()
    {
        var kw = KeywordBox.Text.Trim();
        if (kw.Length == 0) return;
        var s = AppServices.Settings.Settings;
        if (s.ExcludedKeywords.Any(k => string.Equals(k, kw, StringComparison.OrdinalIgnoreCase)))
        {
            KeywordBox.Clear();
            return;
        }
        // 整表替换（读取线程会并发遍历列表，不能原地 Add）
        s.ExcludedKeywords = s.ExcludedKeywords.Append(kw).ToList();
        _keywords.Add(kw);
        AppServices.Settings.Save();
        LogService.Log($"已添加排除关键词：{kw}");
        KeywordBox.Clear();
    }

    private void OnRemoveKeyword(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string kw) return;
        var s = AppServices.Settings.Settings;
        // 整表替换（读取线程会并发遍历列表，不能原地 Remove）
        s.ExcludedKeywords = s.ExcludedKeywords
            .Where(k => !string.Equals(k, kw, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var listItem = _keywords.FirstOrDefault(k => string.Equals(k, kw, StringComparison.OrdinalIgnoreCase));
        if (listItem != null) _keywords.Remove(listItem);
        AppServices.Settings.Save();
        LogService.Log($"已移除排除关键词：{kw}");
    }

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(this,
            "确定要清空全部历史记录吗？此操作不可恢复。",
            "确认清空", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (result != MessageBoxResult.Yes) return;
        try
        {
            var media = AppServices.Store.ClearAll();
            foreach (var m in media) AppServices.Media.Delete(m);
            AppServices.NotifyHistoryChanged();
            RefreshUsage();
            LogService.Log("已手动清空全部历史");
        }
        catch (Exception ex) { LogService.LogEx("清空历史失败", ex); }
    }

    private static string DescribeError(Exception ex)
    {
        var inner = ex.InnerException;
        var message = inner?.Message ?? ex.Message;
        if (message.Contains("SSL", StringComparison.OrdinalIgnoreCase))
            message = "网络连接不安全或被拦截，请检查网络后重试";
        else if (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                 || message.Contains("连接超时", StringComparison.OrdinalIgnoreCase))
            message = "连接 GitHub 超时，请检查网络后重试";
        return message;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        CheckUpdateButton.IsEnabled = false;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        _latestUpdate = null;
        UpdateStatusText.Text = "正在检查 GitHub 最新版本…";
        try
        {
            var latest = await UpdateService.CheckLatestAsync();
            if (latest == null)
            {
                UpdateStatusText.Text = $"当前已是最新版本（v{UpdateService.CurrentVersion.ToString(3)}）";
                return;
            }
            _latestUpdate = latest;
            UpdateStatusText.Text = $"发现新版本 {latest.Tag}，当前版本 v{UpdateService.CurrentVersion.ToString(3)}";
            DownloadUpdateButton.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            LogService.LogEx("检查更新失败", ex);
            UpdateStatusText.Text = "检查失败：" + DescribeError(ex);
        }
        finally
        {
            _updateBusy = false;
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void OnDownloadUpdate(object sender, RoutedEventArgs e)
    {
        if (_updateBusy || _latestUpdate == null) return;
        var confirm = MessageBox.Show(this,
            $"将下载并安装 {_latestUpdate.Tag}。程序会自动退出、更新并重新启动，历史记录和设置会保留。是否继续？",
            "下载并安装更新", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (confirm != MessageBoxResult.Yes) return;

        _updateBusy = true;
        CheckUpdateButton.IsEnabled = false;
        DownloadUpdateButton.IsEnabled = false;
        try
        {
            var progress = new Progress<int>(percent => UpdateStatusText.Text = $"正在下载更新… {percent}%");
            var newFile = await UpdateService.DownloadAsync(_latestUpdate, progress);
            UpdateStatusText.Text = "下载和校验完成，正在安装并重启…";
            UpdateService.StartApplyUpdate(newFile);
            await Task.Delay(500);
            if (Application.Current is App app) app.ExitForUpdate();
        }
        catch (Exception ex)
        {
            LogService.LogEx("下载或安装更新失败", ex);
            UpdateStatusText.Text = "更新失败：" + ex.Message;
            _updateBusy = false;
            CheckUpdateButton.IsEnabled = true;
            DownloadUpdateButton.IsEnabled = true;
        }
    }

    // ---------- 快捷键录制 ----------

    private void OnHotkeyGotFocus(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        _hotkeyRecording = true;
        KeyboardHookService.Suspended = true;
        HotkeyHint.Visibility = Visibility.Collapsed;
        HotkeyBox.Text = "请按下新的组合键…";
    }

    private void OnHotkeyLostFocus(object sender, RoutedEventArgs e)
    {
        if (!_hotkeyRecording) return;
        EndRecording();
    }

    private void EndRecording()
    {
        _hotkeyRecording = false;
        KeyboardHookService.Suspended = false;
        HotkeyHint.Visibility = Visibility.Collapsed;
        ShowHotkey();
    }

    private static HotkeyMods ToMods(ModifierKeys m)
    {
        var r = HotkeyMods.None;
        if (m.HasFlag(ModifierKeys.Control)) r |= HotkeyMods.Ctrl;
        if (m.HasFlag(ModifierKeys.Shift)) r |= HotkeyMods.Shift;
        if (m.HasFlag(ModifierKeys.Alt)) r |= HotkeyMods.Alt;
        if (m.HasFlag(ModifierKeys.Windows)) r |= HotkeyMods.Win;
        return r;
    }

    private void OnHotkeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_hotkeyRecording) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            HotkeyBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            return;
        }

        // 只按了修饰键：仅更新显示，等待主键
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            HotkeyBox.Text = HotkeyFormat.ToString(ToMods(Keyboard.Modifiers), 0);
            HotkeyHint.Visibility = Visibility.Collapsed;
            return;
        }

        var mods = ToMods(Keyboard.Modifiers);
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (!HotkeyFormat.IsValid(mods, vk))
        {
            HotkeyHint.Text = key is >= Key.F1 and <= Key.F24
                ? "该键不可用，请换一个"
                : "普通按键需要搭配 Ctrl 或 Alt 使用（例如 Ctrl+B）";
            HotkeyHint.Visibility = Visibility.Visible;
            return;
        }

        var s = AppServices.Settings.Settings;
        s.HotkeyMods = (int)mods;
        s.HotkeyVk = vk;
        AppServices.Settings.Save();
        LogService.Log($"用户设置快捷键：{HotkeyFormat.ToString(mods, vk)}");
        HotkeyBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    private void OnHotkeyReset(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Settings.Settings;
        s.HotkeyMods = HotkeyFormat.DefaultMods;
        s.HotkeyVk = HotkeyFormat.DefaultVk;
        AppServices.Settings.Save();
        LogService.Log("快捷键已恢复默认 Ctrl + 空格");
        EndRecording();
    }
}
