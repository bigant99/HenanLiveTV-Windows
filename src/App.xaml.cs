using System.Text;
using System.Windows;
using System.Windows.Threading;
using HenanLiveTV.Core;

namespace HenanLiveTV;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        AppPaths.Init();
        Logger.Init();
        SettingsStore.Load();
        Logger.Info($"启动 {UpdateService.CurrentVersionName}，目录 {AppPaths.BaseDir}");

        DispatcherUnhandledException += OnDispatcherUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("未观察的任务异常", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Logger.Error("界面线程异常", e.Exception);
        Logger.SaveCrash(e.Exception.ToString());
        MessageBox.Show(
            "程序遇到一个问题，已记录日志：\n" + e.Exception.Message +
            "\n\n日志位置：" + AppPaths.LogDir,
            AppPaths.AppName, MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnDomainUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Logger.Error("后台线程异常", ex);
            Logger.SaveCrash(ex.ToString());
        }
    }
}
