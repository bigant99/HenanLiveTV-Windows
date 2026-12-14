using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using HenanLiveTV.Core;

namespace HenanLiveTV.Dialogs;

public sealed class OnlineRow : INotifyPropertyChanged
{
    public required OnlineSource.Item Item { get; init; }

    public string Name => Item.Name;

    public string Sub { get; init; } = "";

    private string _stateText = "未下载";
    public string StateText
    {
        get => _stateText;
        private set
        {
            if (_stateText == value) return;
            _stateText = value;
            OnPropertyChanged();
        }
    }

    private string _actionText = "下载";
    public string ActionText
    {
        get => _actionText;
        private set
        {
            if (_actionText == value) return;
            _actionText = value;
            OnPropertyChanged();
        }
    }

    private bool _canDownload = true;
    public bool CanDownload
    {
        get => _canDownload;
        private set
        {
            if (_canDownload == value) return;
            _canDownload = value;
            OnPropertyChanged();
        }
    }

    public void SetBusy(bool busy)
    {
        CanDownload = !busy;
        StateText = busy ? "正在下载…" : StateText;
    }

    public void SetState(string state)
    {
        StateText = state;
        CanDownload = true;
    }

    public void SetLocal(string updated)
    {
        ActionText = "更新";
        StateText = string.IsNullOrWhiteSpace(updated) ? "已下载" : "已下载（" + updated + "）";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class OnlineSourcesWindow : Window
{
    private readonly SourceStore _store;
    private readonly ObservableCollection<OnlineRow> _rows = new();
    private readonly string _userAgent;

    /// <summary>本次会话是否成功下载过在线源（父窗口据此刷新）。</summary>
    public bool Updated { get; private set; }

    public OnlineSourcesWindow(SourceStore store)
    {
        InitializeComponent();
        _store = store;
        _userAgent = SettingsStore.Current.EffectiveUserAgent;
        List.ItemsSource = _rows;
        _ = LoadManifestAsync();
    }

    private async Task LoadManifestAsync()
    {
        var items = await OnlineSource.FetchManifestAsync(_userAgent);
        if (items == null)
        {
            TxtStatus.Text = "清单获取失败（网络受限或仓库不可达），可关闭后重试。";
            return;
        }

        _rows.Clear();
        foreach (var item in items)
        {
            var sub = new List<string>();
            if (item.Channels > 0) sub.Add("约 " + item.Channels + " 个频道");
            if (!string.IsNullOrWhiteSpace(item.Updated)) sub.Add("更新于 " + item.Updated);
            if (!string.IsNullOrWhiteSpace(item.Note)) sub.Add(item.Note);

            var row = new OnlineRow
            {
                Item = item,
                Sub = string.Join(" · ", sub)
            };
            if (OnlineSource.Exists(item)) row.SetLocal(OnlineSource.LastUpdate(item.Key));
            _rows.Add(row);
        }

        TxtStatus.Text = "点选「下载 / 更新」即可；下载后自动进入源列表。";
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not OnlineRow row) return;
        if (!row.CanDownload) return;

        row.SetBusy(true);
        try
        {
            var text = await OnlineSource.DownloadAsync(row.Item, _userAgent);
            var okCount = 0;
            if (text != null)
            {
                var parsed = M3uParser.Parse(text, row.Item.Name, "online_" + row.Item.Key);
                okCount = parsed.Channels.Count;
                if (okCount > 0)
                {
                    OnlineSource.Save(row.Item, text);
                    _store.UpsertFileSource("online_" + row.Item.Key, row.Item.Name,
                        OnlineSource.LocalNameOf(row.Item));
                    Updated = true;
                }
            }

            if (okCount > 0)
            {
                row.SetState("已更新 · " + okCount + " 个频道");
                row.SetLocal(row.Item.Updated);
                TxtStatus.Text = row.Item.Name + " 已更新，共 " + okCount + " 个频道，关闭后生效。";
            }
            else
            {
                row.SetState("下载失败，可重试");
                TxtStatus.Text = row.Item.Name + " 下载失败，可稍后重试。";
            }
        }
        catch (Exception ex)
        {
            row.SetState("下载失败，可重试");
            Logger.Error("在线源下载异常", ex);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
