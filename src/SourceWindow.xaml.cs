using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using HenanLiveTV.Core;
using HenanLiveTV.Dialogs;
using Microsoft.Win32;

namespace HenanLiveTV;

/// <summary>源列表项：绑定开关、状态与删除按钮。</summary>
public sealed class SourceItem : INotifyPropertyChanged
{
    public required SourceDef Def { get; init; }

    public string Title => Def.Name;
    public string TypeLabel => Def.TypeLabel;
    public bool CanDelete => !Def.Builtin;

    private bool _enabled;
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            OnPropertyChanged();
        }
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class SourceWindow : Window
{
    private readonly SourceStore _store = new();
    private readonly ObservableCollection<SourceItem> _items = new();
    private bool _loading;

    public SourceWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTheme.UseDarkTitleBar(this);
        SourceList.ItemsSource = _items;
        Render();
        _ = RefreshAsync();
    }

    private void Render()
    {
        _items.Clear();
        foreach (var def in _store.AllSources())
        {
            _items.Add(new SourceItem
            {
                Def = def,
                Enabled = def.Enabled,
                StatusText = def.Enabled ? "尚未加载" : "已停用"
            });
        }
    }

    private async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        TxtSummary.Text = "正在加载各源状态…";
        try
        {
            var result = await _store.LoadAllAsync(SettingsStore.Current.EffectiveUserAgent);
            foreach (var item in _items)
            {
                var one = result.Results.FirstOrDefault(r => r.Def.Id == item.Def.Id);
                if (one != null) item.StatusText = one.StatusText;
            }

            var total = result.Channels.Count;
            var ok = result.Results.Count(r => r.Error == null && r.Channels.Count > 0);
            var bad = result.Results.Count(r => r.Error != null);
            TxtSummary.Text = "共 " + total + " 个频道 · " + ok + " 个源正常" +
                              (bad > 0 ? " · " + bad + " 个源异常" : "");
        }
        catch (Exception ex)
        {
            TxtSummary.Text = "加载失败，可点「重新加载」重试";
            Logger.Error("源管理加载失败", ex);
        }
        finally
        {
            _loading = false;
        }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnlineSources_Click(object sender, RoutedEventArgs e)
    {
        var window = new OnlineSourcesWindow(_store) { Owner = this };
        window.ShowDialog();
        if (window.Updated)
        {
            Render();
            _ = RefreshAsync();
        }
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not SourceItem item) return;
        var enabled = (element as System.Windows.Controls.CheckBox)?.IsChecked == true;

        if (item.Def.Builtin)
        {
            _store.SetBuiltinEnabled(enabled);
        }
        else
        {
            item.Def.Enabled = enabled;
            _store.Update(item.Def);
        }

        item.Enabled = enabled;
        item.StatusText = enabled ? "已启用，正在重新加载…" : "已停用";
        if (enabled) await RefreshAsync();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not SourceItem item) return;
        var result = MessageBox.Show(this,
            "确定删除「" + item.Def.Name + "」吗？该源下的频道会一并移除。",
            "删除直播源", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        _store.Remove(item.Def.Id);
        Render();
        _ = RefreshAsync();
    }

    private void AddUrl_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AddSourceWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;

        _store.AddSource(dialog.SourceName, SourceStore.KindUrl, dialog.SourceUrl);
        Render();
        _ = RefreshAsync();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入直播源文件",
            Filter = "直播源文件 (*.m3u;*.m3u8;*.txt)|*.m3u;*.m3u8;*.txt|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            if (bytes.Length == 0)
            {
                InfoWindow.Show(this, "导入", "文件为空或无法读取。");
                return;
            }
            if (bytes.Length > 1024 * 1024)
            {
                InfoWindow.Show(this, "导入", "文件超过 1MB，请精简后再导入。");
                return;
            }

            var text = M3uParser.DecodeBytes(bytes);
            var fileName = Path.GetFileName(dialog.FileName);
            var groupName = Path.GetFileNameWithoutExtension(fileName);
            var parsed = M3uParser.Parse(text, groupName, "import");
            if (parsed.Channels.Count == 0)
            {
                InfoWindow.Show(this, "导入", "未解析到频道：" +
                    (parsed.Issues.FirstOrDefault() ?? "请检查文件格式"));
                return;
            }

            var name = string.IsNullOrWhiteSpace(groupName) ? "导入源" : groupName;
            _store.AddSource(name, SourceStore.KindText, text);
            Render();
            _ = RefreshAsync();
            InfoWindow.Show(this, "导入", "已导入 " + parsed.Channels.Count + " 个频道，分组：" + name);
        }
        catch (Exception ex)
        {
            InfoWindow.Show(this, "导入失败", ex.Message);
        }
    }

    private async void ExportM3u_Click(object sender, RoutedEventArgs e)
    {
        var channels = await LoadChannelsAsync();
        if (channels == null) return;
        SaveText(ExportTemplates.FileNameM3u(), ExportTemplates.BuildM3u(channels));
    }

    private async void ExportTxt_Click(object sender, RoutedEventArgs e)
    {
        var channels = await LoadChannelsAsync();
        if (channels == null) return;
        SaveText(ExportTemplates.FileNameTxt(), ExportTemplates.BuildTxt(channels));
    }

    private void ExportTplTxt_Click(object sender, RoutedEventArgs e)
    {
        SaveText(ExportTemplates.FileNameTxtTemplate(), ExportTemplates.TxtTemplate());
    }

    private void ExportTplM3u_Click(object sender, RoutedEventArgs e)
    {
        SaveText(ExportTemplates.FileNameM3uTemplate(), ExportTemplates.M3uTemplate());
    }

    private async Task<List<Channel>?> LoadChannelsAsync()
    {
        TxtSummary.Text = "正在整理频道…";
        try
        {
            var result = await _store.LoadAllAsync(SettingsStore.Current.EffectiveUserAgent);
            if (result.Channels.Count == 0)
            {
                InfoWindow.Show(this, "导出", "没有可导出的频道，请先启用源。");
                await RefreshAsync();
                return null;
            }
            return result.Channels;
        }
        catch (Exception ex)
        {
            InfoWindow.Show(this, "导出", "读取频道失败：" + ex.Message);
            return null;
        }
    }

    private void SaveText(string fileName, string content)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出",
            FileName = fileName,
            Filter = "文本文件 (*.txt;*.m3u)|*.txt;*.m3u|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, content, new UTF8Encoding(true));
            TxtSummary.Text = "已导出：" + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex)
        {
            InfoWindow.Show(this, "导出失败", ex.Message);
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        WindowTheme.OpenFolder(AppPaths.DataDir);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
