using System.Windows;
using System.Windows.Input;
using HenanLiveTV.Core;

namespace HenanLiveTV.Dialogs;

public partial class UpdateWindow : Window
{
    private readonly UpdateService.UpdateInfo _info;
    private bool _busy;

    public UpdateWindow(UpdateService.UpdateInfo info)
    {
        InitializeComponent();
        _info = info;
        TxtVersion.Text = "新版本 " + info.Version;
        TxtSize.Text = "更新包 " + UpdateService.SizeText(info.Size) +
                       "　当前版本 " + UpdateService.CurrentVersionName;
        TxtNotes.Text = string.IsNullOrWhiteSpace(info.Notes)
            ? "优化播放体验与稳定性。"
            : info.Notes;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        BtnUpdate.IsEnabled = false;
        BtnLater.IsEnabled = false;

        try
        {
            TxtState.Text = "正在下载更新包…";
            var progress = new Progress<int>(percent =>
            {
                TxtState.Text = "正在下载更新包… " + percent + "%";
            });

            var zip = await UpdateService.DownloadAsync(_info,
                SettingsStore.Current.EffectiveUserAgent, progress);

            TxtState.Text = "下载完成，正在准备更新…";
            var (ok, message) = UpdateService.ApplyUpdate(zip);
            if (!ok)
            {
                TxtState.Text = message;
                BtnUpdate.IsEnabled = true;
                BtnLater.IsEnabled = true;
                _busy = false;
                return;
            }

            TxtState.Text = message + " 程序即将退出，更新完成后会自动重新启动。";
            await Task.Delay(1200);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Logger.Error("更新失败", ex);
            TxtState.Text = "更新失败：" + ex.Message;
            BtnUpdate.IsEnabled = true;
            BtnLater.IsEnabled = true;
            _busy = false;
        }
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Close();
    }
}
