using System.Windows;
using System.Windows.Input;

namespace HenanLiveTV.Dialogs;

public partial class AddSourceWindow : Window
{
    public AddSourceWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => EdtName.Focus();
    }

    public string SourceName => EdtName.Text.Trim();
    public string SourceUrl => EdtUrl.Text.Trim();

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SourceUrl))
        {
            MessageBox.Show(this, "请填写直播源网址。", "添加网址源", MessageBoxButton.OK, MessageBoxImage.Information);
            EdtUrl.Focus();
            return;
        }
        if (!SourceUrl.Contains("://", StringComparison.Ordinal))
        {
            MessageBox.Show(this, "地址需要以 http:// 或 https:// 开头。", "添加网址源",
                MessageBoxButton.OK, MessageBoxImage.Information);
            EdtUrl.Focus();
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
