using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using HenanLiveTV.Core;

namespace HenanLiveTV.Dialogs;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        var settings = SettingsStore.Current;
        EdtUa.Text = settings.EffectiveUserAgent;
        ChkAutoPlay.IsChecked = settings.AutoPlayLast;
        ChkFullscreen.IsChecked = settings.StartFullscreen;
        TxtVersion.Text = "当前版本 " + UpdateService.CurrentVersionName;
        TxtDataDir.Text = "数据目录：" + AppPaths.DataDir;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ResetUa_Click(object sender, RoutedEventArgs e)
    {
        EdtUa.Text = AppSettings.DefaultUserAgent;
        EdtUa.Focus();
        EdtUa.SelectAll();
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppPaths.DataDir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法打开目录：" + ex.Message, "设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = SettingsStore.Current;
        var ua = EdtUa.Text.Trim();
        settings.UserAgent = string.IsNullOrWhiteSpace(ua) ? AppSettings.DefaultUserAgent : ua;
        settings.AutoPlayLast = ChkAutoPlay.IsChecked == true;
        settings.StartFullscreen = ChkFullscreen.IsChecked == true;
        SettingsStore.Save();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
