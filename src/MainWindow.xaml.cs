using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HenanLiveTV.Core;
using HenanLiveTV.Dialogs;

namespace HenanLiveTV;

public partial class MainWindow : Window
{
    private const string FavoriteGroupKey = "★收藏";

    private sealed record GroupTab(string? Key, string Label);

    private readonly SourceStore _store = new();
    private List<Channel> _all = new();
    private List<SourceResult> _results = new();
    private List<GroupTab> _groups = new();

    private string? _currentGroup;
    private bool _loading;
    private bool _suppressGroupEvent;
    private bool _crashChecked;
    private bool _autoPlayDone;
    private bool _playerOpen;
    private bool _silentUpdateRunning;
    private Rect _savedBounds;
    private WindowState _savedState = WindowState.Normal;

    public MainWindow()
    {
        InitializeComponent();

        var settings = SettingsStore.Current;
        Width = Math.Max(MinWidth, settings.WindowWidth);
        Height = Math.Max(MinHeight, settings.WindowHeight);
        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            Left = settings.WindowLeft.Value;
            Top = settings.WindowTop.Value;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
            Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        }
        EnsureOnScreen();
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;

        SourceInitialized += (_, _) => WindowTheme.UseDarkTitleBar(this);
        Loaded += OnLoaded;
        Closed += OnClosed;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Activated += OnFirstActivated;
    }

    private bool _initialFocusDone;

    private void OnFirstActivated(object? sender, EventArgs e)
    {
        if (_initialFocusDone) return;
        _initialFocusDone = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ChannelList.IsKeyboardFocusWithin) ChannelList.Focus();
        }), DispatcherPriority.Input);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_crashChecked)
        {
            _crashChecked = true;
            var log = Logger.TakeCrashLog();
            if (log != null)
            {
                InfoWindow.Show(this, "上次异常退出，已记录日志",
                    "程序上次没有正常退出，以下为最后的日志片段：\n\n" + Tail(log, 1600));
            }
        }

        await RefreshAsync(true);
        ChannelList.Focus();

        if (SettingsStore.Current.AutoPlayLast && !_autoPlayDone)
        {
            _autoPlayDone = true;
            await Task.Delay(450);
            AutoPlayLast();
        }

        _ = SilentUpdateCheckAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try
        {
            var settings = SettingsStore.Current;
            settings.WindowMaximized = WindowState == WindowState.Maximized;
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;
            settings.WindowWidth = bounds.Width;
            settings.WindowHeight = bounds.Height;
            settings.WindowLeft = bounds.Left;
            settings.WindowTop = bounds.Top;
            SettingsStore.Save();
        }
        catch
        {
            // 忽略
        }
    }

    // ---------------- 加载与渲染 ----------------

    private async Task RefreshAsync(bool keepGroup)
    {
        if (_loading) return;
        _loading = true;
        LoadingBox.Visibility = Visibility.Visible;
        TxtStatus.Text = "正在加载…";
        try
        {
            var result = await _store.LoadAllAsync(SettingsStore.Current.EffectiveUserAgent);
            _all = result.Channels;
            _results = result.Results;
            ApplyGroups(keepGroup);
            RenderChannels();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            Logger.Error("加载频道失败", ex);
            TxtStatus.Text = "加载失败：" + ex.Message + "（点此查看）";
        }
        finally
        {
            _loading = false;
            LoadingBox.Visibility = Visibility.Collapsed;
        }
    }

    private void ApplyGroups(bool keepGroup)
    {
        var tabs = new List<GroupTab>
        {
            new(null, "全部频道"),
            new(FavoriteGroupKey, "★ 收藏")
        };
        tabs.AddRange(_all.Select(c => c.DisplayGroup).Distinct().Select(g => new GroupTab(g, g)));
        _groups = tabs;

        _suppressGroupEvent = true;
        GroupList.ItemsSource = tabs;
        var desired = keepGroup ? _currentGroup : null;
        var index = tabs.FindIndex(t => t.Key == desired);
        GroupList.SelectedIndex = index >= 0 ? index : 0;
        _currentGroup = tabs[GroupList.SelectedIndex].Key;
        _suppressGroupEvent = false;
    }

    private void RenderChannels()
    {
        var selected = (ChannelList.SelectedItem as ChannelRow)?.Channel;

        IEnumerable<Channel> filtered = _currentGroup switch
        {
            null => _all,
            FavoriteGroupKey => _all.Where(Favorites.IsFavorite),
            _ => _all.Where(c => c.DisplayGroup == _currentGroup)
        };

        var rows = filtered
            .OrderByDescending(Favorites.IsFavorite)
            .Select(c => new ChannelRow
            {
                Channel = c,
                Detail = c.DisplayGroup + " · " + LineCount(c) + " 条线路",
                IsFavorite = Favorites.IsFavorite(c)
            })
            .ToList();

        ChannelList.ItemsSource = rows;

        if (selected != null)
        {
            var index = rows.FindIndex(r =>
                r.Channel.Name == selected.Name && r.Channel.DisplayGroup == selected.DisplayGroup);
            if (index >= 0)
            {
                ChannelList.SelectedItem = rows[index];
                ChannelList.ScrollIntoView(rows[index]);
            }
            else
            {
                ChannelList.SelectedItem = rows.FirstOrDefault();
            }
        }
        else
        {
            ChannelList.SelectedItem = rows.FirstOrDefault();
        }

        TxtHint.Text = _currentGroup == FavoriteGroupKey && rows.Count == 0
            ? "暂无收藏：在频道上按 F 键即可收藏，收藏的频道会自动置顶"
            : "方向键选择 · 回车播放 · F 收藏 · 双击播放 · Ctrl+S 源管理";
    }

    private int LineCount(Channel channel)
    {
        return _all.Count(c => c.DisplayGroup == channel.DisplayGroup && c.Name == channel.Name);
    }

    private void UpdateStatus()
    {
        var ok = _results.Count(r => r.Error == null && r.Channels.Count > 0);
        var bad = _results.Count(r => r.Error != null);
        var text = "共 " + _all.Count + " 个频道 · " + ok + " 个源正常";
        if (bad > 0) text += " · " + bad + " 个源异常";

        if (ChannelList.SelectedItem is ChannelRow row)
        {
            text = row.Name + "   |   " + text;
        }
        TxtStatus.Text = text;
    }

    // ---------------- 交互 ----------------

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync(true);
        ChannelList.Focus();
    }

    private async void Sources_Click(object sender, RoutedEventArgs e)
    {
        var window = new SourceWindow { Owner = this };
        window.ShowDialog();
        await RefreshAsync(true);
        ChannelList.Focus();
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var window = new SettingsWindow { Owner = this };
        if (window.ShowDialog() == true)
        {
            await RefreshAsync(true);
        }
        ChannelList.Focus();
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        TxtStatus.Text = "正在检查更新…";
        var info = await UpdateService.CheckAsync(SettingsStore.Current.EffectiveUserAgent);
        SettingsStore.Current.LastUpdateCheck = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        SettingsStore.Save();

        if (info == null)
        {
            InfoWindow.Show(this, "检查更新", "网络不可用，或更新服务暂时无响应，请稍后再试。");
        }
        else if (!UpdateService.IsNewer(info))
        {
            InfoWindow.Show(this, "检查更新", "已是最新版本 " + UpdateService.CurrentVersionName + "。");
        }
        else
        {
            var window = new UpdateWindow(info) { Owner = this };
            window.ShowDialog();
        }
        UpdateStatus();
    }

    private async Task SilentUpdateCheckAsync()
    {
        if (_silentUpdateRunning) return;
        var settings = SettingsStore.Current;
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        if (now - settings.LastUpdateCheck < 24L * 3600 * 1000) return;

        _silentUpdateRunning = true;
        try
        {
            var info = await UpdateService.CheckAsync(settings.EffectiveUserAgent);
            settings.LastUpdateCheck = now;
            SettingsStore.Save();
            if (info == null || !UpdateService.IsNewer(info) || _playerOpen) return;
            var window = new UpdateWindow(info) { Owner = this };
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            Logger.Warn("静默检查更新失败：" + ex.Message);
        }
        finally
        {
            _silentUpdateRunning = false;
        }
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressGroupEvent || GroupList.SelectedItem is not GroupTab tab) return;
        _currentGroup = tab.Key;
        RenderChannels();
        UpdateStatus();
        ChannelList.Focus();
    }

    private void ChannelList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
    }

    private async void ChannelList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter || e.Key == Key.Space)
        {
            PlaySelected();
            e.Handled = true;
        }
        else if (e.Key == Key.F)
        {
            ToggleSelectedFavorite();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            await RefreshAsync(true);
            e.Handled = true;
        }
    }

    private void ChannelList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        PlaySelected();
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            await RefreshAsync(true);
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Sources_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void TxtStatus_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ShowSourceDetail();
    }

    // ---------------- 播放 ----------------

    private void PlaySelected()
    {
        if (ChannelList.SelectedItem is not ChannelRow row)
        {
            Logger.Warn("播放失败：列表没有选中频道");
            return;
        }
        var list = ChannelList.ItemsSource?.Cast<ChannelRow>().Select(r => r.Channel).ToList() ?? new List<Channel>();
        var index = list.FindIndex(c => c.Url == row.Channel.Url && c.Name == row.Channel.Name);
        Logger.Info("列表播放：" + row.Channel.Name + " 序号 " + index + "/" + list.Count);
        OpenPlayer(row.Channel, list, Math.Max(index, 0));
    }

    private void OpenPlayer(Channel channel, List<Channel> list, int index)
    {
        if (list.Count == 0) return;

        PlaySession.AllChannels = _all;
        PlaySession.Channels = list;
        PlaySession.Index = Math.Clamp(index, 0, list.Count - 1);
        SettingsStore.SetLastPlayed(channel);

        _savedState = WindowState;
        _savedBounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        Logger.Info($"进入播放前主窗口 bounds={_savedBounds} state={_savedState}");

        var player = new PlayerWindow();
        _playerOpen = true;
        player.Closed += (_, _) =>
        {
            _playerOpen = false;
            RestoreMainWindow();
        };

        Hide();
        player.Show();
    }

    private void RestoreMainWindow()
    {
        try
        {
            if (_savedState == WindowState.Maximized)
            {
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                Left = _savedBounds.Left;
                Top = _savedBounds.Top;
                Width = Math.Max(MinWidth, _savedBounds.Width);
                Height = Math.Max(MinHeight, _savedBounds.Height);
            }
            EnsureOnScreen();
        }
        catch (Exception ex)
        {
            Logger.Warn("恢复主窗口位置失败：" + ex.Message);
        }

        Show();
        Activate();
        RenderChannels();
        UpdateStatus();
        Dispatcher.BeginInvoke(new Action(() => ChannelList.Focus()), DispatcherPriority.Input);
        Logger.Info($"回到主界面：state={WindowState} left={Left:F0} top={Top:F0} w={Width:F0} h={Height:F0}");
    }

    private void EnsureOnScreen()
    {
        if (WindowState == WindowState.Maximized) return;
        var left = SystemParameters.VirtualScreenLeft;
        var top = SystemParameters.VirtualScreenTop;
        var right = left + SystemParameters.VirtualScreenWidth;
        var bottom = top + SystemParameters.VirtualScreenHeight;
        var visible = Left + Width > left + 120 && Left < right - 120 &&
                      Top + 80 > top && Top < bottom - 80;
        if (visible) return;

        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        Logger.Warn($"主窗口位置异常，已重置到 {Left:F0},{Top:F0}");
    }

    private void AutoPlayLast()
    {
        var settings = SettingsStore.Current;
        if (string.IsNullOrWhiteSpace(settings.LastChannelName)) return;

        var target = _all.FirstOrDefault(c =>
                         c.DisplayGroup == settings.LastChannelGroup && c.Name == settings.LastChannelName)
                     ?? _all.FirstOrDefault(c => c.Url == settings.LastChannelUrl);
        if (target == null) return;

        var group = _all.Where(c => c.DisplayGroup == target.DisplayGroup).ToList();
        var index = group.FindIndex(c => c.Url == target.Url);
        OpenPlayer(target, group, Math.Max(index, 0));
    }

    // ---------------- 收藏与详情 ----------------

    private void ToggleSelectedFavorite()
    {
        if (ChannelList.SelectedItem is not ChannelRow row) return;
        var added = Favorites.Toggle(row.Channel);
        TxtHint.Text = (added ? "已收藏：" : "已取消收藏：") + row.Channel.Name;
        RenderChannels();
        UpdateStatus();
    }

    private void MenuPlay_Click(object sender, RoutedEventArgs e) => PlaySelected();

    private void MenuFavorite_Click(object sender, RoutedEventArgs e) => ToggleSelectedFavorite();

    private void MenuCopy_Click(object sender, RoutedEventArgs e)
    {
        if (ChannelList.SelectedItem is not ChannelRow row) return;
        try
        {
            Clipboard.SetText(row.Url);
            TxtHint.Text = "已复制地址：" + row.Url;
        }
        catch (Exception ex)
        {
            TxtHint.Text = "复制失败：" + ex.Message;
        }
    }

    private void MenuDetail_Click(object sender, RoutedEventArgs e)
    {
        if (ChannelList.SelectedItem is not ChannelRow row) return;
        var lines = _all.Where(c => c.DisplayGroup == row.Channel.DisplayGroup && c.Name == row.Channel.Name)
            .ToList();
        var text = "名称：" + row.Channel.Name + "\n" +
                   "分组：" + row.Channel.DisplayGroup + "\n" +
                   "收藏：" + (Favorites.IsFavorite(row.Channel) ? "是" : "否") + "\n" +
                   "线路：" + lines.Count + " 条\n\n";
        for (var i = 0; i < lines.Count; i++)
        {
            text += (i + 1) + ". " + lines[i].Url + "\n";
        }
        text += "\n播放时会优先使用上次成功的线路，失败会自动切换。";
        InfoWindow.Show(this, "频道详情", text);
    }

    private void ShowSourceDetail()
    {
        if (_results.Count == 0)
        {
            InfoWindow.Show(this, "各源加载情况", "暂无加载结果，请先刷新。");
            return;
        }

        var text = "";
        foreach (var item in _results)
        {
            text += "【" + item.Def.Name + "】" + item.Def.TypeLabel + "  " + item.StatusText;
            if (item.Error == null && item.Channels.Count > 0) text += "（" + item.Format + "）";
            text += "\n";
        }
        InfoWindow.Show(this, "各源加载情况", text);
    }

    private static string Tail(string value, int length)
    {
        return value.Length <= length ? value : value[^length..];
    }
}
