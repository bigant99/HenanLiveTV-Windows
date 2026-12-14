using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HenanLiveTV.Core;
using HenanLiveTV.Dialogs;

namespace HenanLiveTV;

public partial class PlayerWindow : Window
{
    private sealed record PanelGroup(string Key, string Label);

    private const string AllGroupKey = "__all";
    private const string FavoriteGroupKey = "__fav";

    private VlcEngine? _engine;
    private List<Channel> _all = new();
    private List<Channel> _channels = new();
    private int _channelIndex;
    private List<Channel> _candidates = new();
    private int _candidateIndex;
    private string _currentUrl = "";
    private int _playSeq;
    private bool _ready;
    private bool _errorVisible;
    private bool _panelVisible;
    private bool _closing;
    private bool _loaded;
    private bool _isFullscreen;
    private bool _suppressGroupChange;

    private int _volume = 100;
    private int _volumeBeforeMute = 100;
    private bool _muted;

    private readonly DispatcherTimer _infoTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _watchdog = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    private List<PanelGroup> _panelGroups = new();
    private string _panelGroupKey = AllGroupKey;
    private bool _panelFocusGroups;

    public PlayerWindow()
    {
        InitializeComponent();

        _volume = Math.Clamp(SettingsStore.Current.Volume, 0, 130);
        _volumeBeforeMute = _volume > 0 ? _volume : 100;

        if (SettingsStore.Current.StartFullscreen)
        {
            _isFullscreen = true;
            WindowState = WindowState.Maximized;
        }

        _infoTimer.Tick += (_, _) =>
        {
            _infoTimer.Stop();
            if (!_panelVisible) InfoBar.Visibility = Visibility.Collapsed;
        };
        _watchdog.Tick += (_, _) =>
        {
            _watchdog.Stop();
            if (!_ready && !_closing) HandleFail("连接超时（20 秒内未出画面）");
        };
        _volumeTimer.Tick += (_, _) =>
        {
            _volumeTimer.Stop();
            VolumeBox.Visibility = Visibility.Collapsed;
        };

        PreviewKeyDown += Overlay_PreviewKeyDown;
        Closed += OnClosed;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        _all = PlaySession.AllChannels.ToList();
        _channels = PlaySession.Channels.ToList();
        if (_channels.Count == 0)
        {
            MessageBox.Show("没有可播放的频道，请先在列表中加载频道。", "播放", MessageBoxButton.OK,
                MessageBoxImage.Information);
            Close();
            return;
        }

        if (!EnsureEngine()) return;

        Overlay.Focus();
        PlayChannel(PlaySession.Index);
        if (!SettingsStore.Current.KeyHintShown)
        {
            SettingsStore.Current.KeyHintShown = true;
            SettingsStore.Save();
            TxtSourceInfo.Text = "Enter 呼出频道列表 · ←/→ 换台 · F11 全屏 · Esc 返回";
            ShowInfoTemporarily();
        }
    }

    private bool EnsureEngine()
    {
        if (_engine != null) return true;
        try
        {
            _engine = new VlcEngine(SettingsStore.Current.EffectiveUserAgent);
            _engine.Volume = _volume;
            _engine.Playing += () => Dispatcher.BeginInvoke(new Action(OnPlaying));
            _engine.Buffering += () => Dispatcher.BeginInvoke(new Action(OnBuffering));
            _engine.Failed += reason => Dispatcher.BeginInvoke(new Action(() => HandleFail(reason)));
            _engine.EndReached += () => Dispatcher.BeginInvoke(new Action(() => HandleFail("直播已结束或地址失效")));
            Video.ApplyTemplate();
            Video.MediaPlayer = _engine.Player;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("播放器初始化失败", ex);
            ShowError("播放器组件初始化失败：" + ex.Message +
                      "\n\n请确认程序目录下包含 libvlc 文件夹（解压时请完整解压，不要只复制 exe）。");
            return false;
        }
    }

    // ---------------- 播放 ----------------

    private void PlayChannel(int index)
    {
        if (_channels.Count == 0) return;
        var size = _channels.Count;
        _channelIndex = ((index % size) + size) % size;
        var channel = _channels[_channelIndex];

        var same = _all.Where(c => c.DisplayGroup == channel.DisplayGroup && c.Name == channel.Name).ToList();
        if (same.Count == 0) same = new List<Channel> { channel };

        var preferred = PreferredLines.Get(PreferredLines.Key(channel));
        _candidates = same
            .OrderByDescending(c => c.Url == preferred
                ? 3
                : LineHealth.IsRecentlyOk(c.Url)
                    ? 2
                    : LineHealth.LastFail(c.Url) == 0 ? 1 : 0)
            .ToList();

        var indexOfCurrent = _candidates.FindIndex(c => c.Url == channel.Url);
        _candidateIndex = Math.Max(indexOfCurrent, 0);

        _playSeq++;
        SettingsStore.SetLastPlayed(channel);
        Title = channel.Name + " - 河南电视直播";
        UpdateInfo(channel);
        _ready = false;

        if (_engine != null) PreparePlayback();
    }

    private void PreparePlayback()
    {
        var channel = _channels[_channelIndex];
        var preferred = PreferredLines.Get(PreferredLines.Key(channel));
        if (preferred != null && LineHealth.IsRecentlyOk(preferred))
        {
            var index = _candidates.FindIndex(c => c.Url == preferred);
            if (index >= 0)
            {
                _candidateIndex = index;
                StartCurrent();
                return;
            }
        }

        if (_candidates.Count <= 1)
        {
            _candidateIndex = 0;
            StartCurrent();
            return;
        }

        var seq = _playSeq;
        ShowLoading("正在检测可用线路…");
        _ = ProbeAndStartAsync(seq);
    }

    private async Task ProbeAndStartAsync(int seq)
    {
        string? found;
        try
        {
            found = await LineProbe.ProbeFirstAsync(
                _candidates.Select(c => c.Url).ToList(),
                SettingsStore.Current.EffectiveUserAgent,
                2200);
        }
        catch
        {
            found = null;
        }

        if (_closing || seq != _playSeq) return;
        var index = found == null ? -1 : _candidates.FindIndex(c => c.Url == found);
        _candidateIndex = index >= 0 ? index : 0;
        StartCurrent();
    }

    private void StartCurrent()
    {
        if (_engine == null) return;
        if (_candidateIndex < 0 || _candidateIndex >= _candidates.Count) return;

        var channel = _candidates[_candidateIndex];
        _currentUrl = channel.Url;
        HideError();
        ShowLoading(_candidates.Count > 1
            ? "正在连接… 线路 " + (_candidateIndex + 1) + "/" + _candidates.Count
            : "正在连接…");
        UpdateInfo(channel);
        _ready = false;

        _engine.Play(channel.Url);
        ArmWatchdog();
    }

    private void OnPlaying()
    {
        if (_closing) return;
        _ready = true;
        CancelWatchdog();
        HideLoading();
        HideError();
        OnLineReady();
    }

    private void OnBuffering()
    {
        if (_closing || _ready) return;
        ShowLoading("正在缓冲…");
    }

    private void OnLineReady()
    {
        if (string.IsNullOrWhiteSpace(_currentUrl)) return;
        LineHealth.MarkOk(_currentUrl);
        if (_candidateIndex >= 0 && _candidateIndex < _candidates.Count)
        {
            var channel = _candidates[_candidateIndex];
            PreferredLines.Set(PreferredLines.Key(channel), _currentUrl);
        }
    }

    private void HandleFail(string reason)
    {
        if (_closing) return;
        CancelWatchdog();
        HideLoading();
        _ready = false;
        LineHealth.MarkFail(_currentUrl);

        var next = _candidateIndex + 1;
        while (next < _candidates.Count && _candidates[next].Url == _currentUrl) next++;

        if (next < _candidates.Count)
        {
            _candidateIndex = next;
            ShowLoading("线路不可用，正在切换备用线路…");
            StartCurrent();
        }
        else
        {
            ShowError(reason);
        }
    }

    private void ArmWatchdog()
    {
        _watchdog.Stop();
        _watchdog.Start();
    }

    private void CancelWatchdog() => _watchdog.Stop();

    private void ShowLoading(string text)
    {
        TxtLoading.Text = text;
        LoadingBox.Visibility = Visibility.Visible;
    }

    private void HideLoading() => LoadingBox.Visibility = Visibility.Collapsed;

    private void ShowError(string reason)
    {
        ClosePanel();
        _errorVisible = true;
        ErrorBox.Visibility = Visibility.Visible;
        InfoBar.Visibility = Visibility.Collapsed;
        TxtError.Text = reason +
                        "\n\n可检查网络后重试，或按 Esc 返回频道列表，在「源管理」中更换可用源。";
        try
        {
            _engine?.Stop();
        }
        catch
        {
            // 忽略
        }
        BtnRetry.Focus();
    }

    private void HideError()
    {
        if (!_errorVisible) return;
        _errorVisible = false;
        ErrorBox.Visibility = Visibility.Collapsed;
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        HideError();
        if (!EnsureEngine()) return;
        _candidateIndex = 0;
        StartCurrent();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateInfo(Channel channel)
    {
        TxtChannel.Text = channel.Name;
        var sb = new System.Text.StringBuilder();
        sb.Append(channel.DisplayGroup);
        if (_candidates.Count > 1)
        {
            sb.Append("  ·  线路 ").Append(_candidateIndex + 1).Append('/').Append(_candidates.Count);
        }
        sb.Append("  ·  ").Append(HostOf(channel.Url));
        sb.Append("  ·  Enter 呼出频道列表");
        TxtSourceInfo.Text = sb.ToString();
        if (!_panelVisible) ShowInfoTemporarily();
    }

    private void ShowInfoTemporarily()
    {
        if (_panelVisible) return;
        _infoTimer.Stop();
        InfoBar.Visibility = Visibility.Visible;
        _infoTimer.Start();
    }

    private void ToggleInfo()
    {
        if (InfoBar.Visibility == Visibility.Visible)
        {
            _infoTimer.Stop();
            InfoBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ShowInfoTemporarily();
        }
    }

    private static string HostOf(string url)
    {
        try
        {
            var uri = new Uri(url);
            return string.IsNullOrWhiteSpace(uri.Host) ? "直播流" : uri.Host;
        }
        catch
        {
            return "直播流";
        }
    }

    // ---------------- 频道面板 ----------------

    private void OpenPanel()
    {
        if (_errorVisible || _channels.Count == 0) return;
        _panelVisible = true;
        Panel.Visibility = Visibility.Visible;
        InfoBar.Visibility = Visibility.Collapsed;
        _infoTimer.Stop();
        _panelFocusGroups = false;

        var current = _channels[_channelIndex];
        _panelGroupKey = current.DisplayGroup;
        _panelGroups = new List<PanelGroup>
        {
            new(AllGroupKey, "全部频道"),
            new(FavoriteGroupKey, "★ 收藏")
        };
        _panelGroups.AddRange(_all.Select(c => c.DisplayGroup).Distinct().Select(g => new PanelGroup(g, g)));
        if (_panelGroups.All(g => g.Key != _panelGroupKey)) _panelGroupKey = AllGroupKey;

        _suppressGroupChange = true;
        GroupList.ItemsSource = _panelGroups;
        GroupList.SelectedItem = _panelGroups.First(g => g.Key == _panelGroupKey);
        _suppressGroupChange = false;

        RefreshPanelChannels();

        Dispatcher.BeginInvoke(new Action(() =>
        {
            ActivateOverlay();
            _panelFocusGroups = false;
            ChannelList.Focus();
            if (ChannelList.SelectedItem is ChannelRow row) ChannelList.ScrollIntoView(row);
        }), DispatcherPriority.Input);
    }

    private void ClosePanel()
    {
        if (!_panelVisible) return;
        _panelVisible = false;
        Panel.Visibility = Visibility.Collapsed;
        Overlay.Focus();
        ShowInfoTemporarily();
    }

    private void ActivateOverlay()
    {
        try
        {
            var window = Window.GetWindow(Overlay);
            if (window != null && !ReferenceEquals(window, this)) window.Activate();
        }
        catch
        {
            // 忽略
        }
    }

    private void RefreshPanelChannels()
    {
        var current = _channels.ElementAtOrDefault(_channelIndex);

        IEnumerable<Channel> source = _panelGroupKey switch
        {
            AllGroupKey => _all,
            FavoriteGroupKey => _all.Where(Favorites.IsFavorite),
            _ => _all.Where(c => c.DisplayGroup == _panelGroupKey)
        };

        var list = source.OrderByDescending(Favorites.IsFavorite).ToList();
        var rows = list.Select(c => new ChannelRow
        {
            Channel = c,
            Detail = LineCount(c) + " 条线路 · " + c.DisplayGroup,
            IsFavorite = Favorites.IsFavorite(c),
            IsCurrent = current != null && c.Url == current.Url && c.DisplayGroup == current.DisplayGroup
        }).ToList();

        ChannelList.ItemsSource = rows;
        var label = _panelGroups.FirstOrDefault(g => g.Key == _panelGroupKey)?.Label ?? "全部频道";
        TxtPanelTitle.Text = label;
        TxtPanelCount.Text = rows.Count + " 个";

        if (rows.Count == 0)
        {
            ChannelList.SelectedIndex = -1;
            return;
        }
        var index = rows.FindIndex(r => r.IsCurrent);
        if (index < 0) index = 0;
        ChannelList.SelectedItem = rows[index];
        ChannelList.ScrollIntoView(rows[index]);
    }

    private int LineCount(Channel channel)
    {
        return _all.Count(c => c.DisplayGroup == channel.DisplayGroup && c.Name == channel.Name);
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressGroupChange || !_panelVisible) return;
        if (GroupList.SelectedItem is not PanelGroup group) return;
        _panelGroupKey = group.Key;
        RefreshPanelChannels();
        ChannelList.Focus();
    }

    private void ChannelList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        PlayFromPanel();
    }

    private void PlayFromPanel()
    {
        if (ChannelList.SelectedItem is not ChannelRow row)
        {
            Logger.Warn("面板切换失败：没有选中频道");
            return;
        }

        var group = _all.Where(c => c.DisplayGroup == row.Channel.DisplayGroup).ToList();
        if (group.Count == 0) group = new List<Channel> { row.Channel };
        var index = group.FindIndex(c => c.Url == row.Channel.Url && c.Name == row.Channel.Name);
        Logger.Info("面板切换：" + row.Channel.Name + " 分组内序号 " + index);

        _channels = group;
        PlaySession.Channels = group;
        ClosePanel();
        PlayChannel(Math.Max(index, 0));
    }

    private void ToggleFavorite(Channel channel)
    {
        var added = Favorites.Toggle(channel);
        TxtSourceInfo.Text = (added ? "已收藏：" : "已取消收藏：") + channel.Name;
        if (_panelVisible) RefreshPanelChannels();
    }

    // ---------------- 键盘与鼠标 ----------------

    private void Overlay_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_panelVisible)
        {
            HandlePanelKey(e);
            return;
        }

        if (_errorVisible)
        {
            if (e.Key == Key.Escape) Close();
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (e.Key == Key.Up)
            {
                AdjustVolume(5);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Down)
            {
                AdjustVolume(-5);
                e.Handled = true;
                return;
            }
        }

        switch (e.Key)
        {
            case Key.Left:
            case Key.PageUp:
            case Key.MediaPreviousTrack:
                PlayChannel(_channelIndex - 1);
                e.Handled = true;
                break;
            case Key.Right:
            case Key.PageDown:
            case Key.MediaNextTrack:
                PlayChannel(_channelIndex + 1);
                e.Handled = true;
                break;
            case Key.Up:
            case Key.Down:
                ToggleInfo();
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                OpenPanel();
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.F11:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.F:
                if (_channels.Count > 0) ToggleFavorite(_channels[_channelIndex]);
                e.Handled = true;
                break;
            case Key.M:
                ToggleMute();
                e.Handled = true;
                break;
        }
    }

    private void HandlePanelKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                ClosePanel();
                e.Handled = true;
                break;
            case Key.Enter:
            case Key.Space:
                PlayFromPanel();
                e.Handled = true;
                break;
            case Key.Up:
                if (_panelFocusGroups) MoveGroup(-1);
                else MoveChannel(-1);
                e.Handled = true;
                break;
            case Key.Down:
                if (_panelFocusGroups) MoveGroup(1);
                else MoveChannel(1);
                e.Handled = true;
                break;
            case Key.Left:
                _panelFocusGroups = true;
                GroupList.Focus();
                e.Handled = true;
                break;
            case Key.Right:
                _panelFocusGroups = false;
                ChannelList.Focus();
                e.Handled = true;
                break;
            case Key.F:
                if (ChannelList.SelectedItem is ChannelRow row)
                {
                    ToggleFavorite(row.Channel);
                    e.Handled = true;
                }
                break;
        }
    }

    private void MoveChannel(int delta)
    {
        if (ChannelList.Items.Count == 0) return;
        var index = Math.Clamp(ChannelList.SelectedIndex + delta, 0, ChannelList.Items.Count - 1);
        ChannelList.SelectedIndex = index;
        if (ChannelList.Items[index] is object item) ChannelList.ScrollIntoView(item);
        ChannelList.Focus();
    }

    private void MoveGroup(int delta)
    {
        if (_panelGroups.Count == 0) return;
        var index = Math.Clamp(GroupList.SelectedIndex + delta, 0, _panelGroups.Count - 1);
        GroupList.SelectedIndex = index;
        GroupList.ScrollIntoView(_panelGroups[index]);
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_panelVisible && !_errorVisible) ShowInfoTemporarily();
    }

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            ToggleFullscreen();
            return;
        }

        if (_panelVisible)
        {
            if (Panel.IsMouseOver) return;
            ClosePanel();
            return;
        }

        if (!_errorVisible) OpenPanel();
    }

    private void Overlay_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_panelVisible || _errorVisible) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            AdjustVolume(e.Delta > 0 ? 5 : -5);
        }
        else
        {
            PlayChannel(e.Delta > 0 ? _channelIndex - 1 : _channelIndex + 1);
        }
        e.Handled = true;
    }

    private void Overlay_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var playItem = new MenuItem { Header = "频道列表（Enter）" };
        playItem.Click += (_, _) => OpenPanel();
        menu.Items.Add(playItem);

        var fullscreenItem = new MenuItem { Header = "切换全屏（F11）" };
        fullscreenItem.Click += (_, _) => ToggleFullscreen();
        menu.Items.Add(fullscreenItem);

        menu.Items.Add(new Separator());

        var sourceItem = new MenuItem { Header = "源管理…" };
        sourceItem.Click += (_, _) => OpenSourceManager();
        menu.Items.Add(sourceItem);

        var settingsItem = new MenuItem { Header = "设置…" };
        settingsItem.Click += (_, _) => OpenSettings();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "退出应用" };
        exitItem.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(exitItem);

        menu.PlacementTarget = Overlay;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void OpenSourceManager()
    {
        ClosePanel();
        var window = new SourceWindow { Owner = this };
        window.ShowDialog();
        // 源变化后返回主界面重新加载
        Close();
    }

    private void OpenSettings()
    {
        ClosePanel();
        var window = new SettingsWindow { Owner = this };
        window.ShowDialog();
    }

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        if (_isFullscreen)
        {
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            Width = 1100;
            Height = 700;
            Left = Math.Max(0, (SystemParameters.PrimaryScreenWidth - Width) / 2);
            Top = Math.Max(0, (SystemParameters.PrimaryScreenHeight - Height) / 2);
        }
        ShowInfoTemporarily();
    }

    private void AdjustVolume(int delta)
    {
        _volume = Math.Clamp(_volume + delta, 0, 130);
        _muted = _volume == 0;
        if (_engine != null) _engine.Volume = _volume;
        SettingsStore.Current.Volume = _volume;

        TxtVolume.Text = "音量 " + _volume + "%";
        VolumeBar.Width = 180.0 * _volume / 130.0;
        VolumeBox.Visibility = Visibility.Visible;
        _volumeTimer.Stop();
        _volumeTimer.Start();
    }

    private void ToggleMute()
    {
        if (_muted)
        {
            _volume = _volumeBeforeMute;
            _muted = false;
        }
        else
        {
            _volumeBeforeMute = _volume;
            _volume = 0;
            _muted = true;
        }
        if (_engine != null) _engine.Volume = _volume;
        SettingsStore.Current.Volume = _volume;
        TxtVolume.Text = _muted ? "已静音" : "音量 " + _volume + "%";
        VolumeBar.Width = 180.0 * _volume / 130.0;
        VolumeBox.Visibility = Visibility.Visible;
        _volumeTimer.Stop();
        _volumeTimer.Start();
    }

    // ---------------- 退出 ----------------

    private void OnClosed(object? sender, EventArgs e)
    {
        _closing = true;
        _infoTimer.Stop();
        _watchdog.Stop();
        _volumeTimer.Stop();

        SettingsStore.Current.Volume = _volume;
        SettingsStore.Save();

        try
        {
            Video.MediaPlayer = null;
        }
        catch
        {
            // 忽略
        }
        try
        {
            _engine?.Dispose();
        }
        catch
        {
            // 忽略
        }
        _engine = null;

        try
        {
            Video.Dispose();
        }
        catch
        {
            // 忽略
        }
    }
}
