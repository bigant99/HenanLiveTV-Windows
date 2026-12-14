using System.Windows;
using System.Windows.Input;

namespace HenanLiveTV.Dialogs;

public partial class InfoWindow : Window
{
    public InfoWindow()
    {
        InitializeComponent();
    }

    public static void Show(Window? owner, string title, string body, string okText = "关闭")
    {
        var window = new InfoWindow
        {
            Owner = owner,
            Title = title
        };
        window.TxtTitle.Text = title;
        window.TxtBody.Text = body;
        window.BtnOk.Content = okText;
        window.ShowDialog();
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
