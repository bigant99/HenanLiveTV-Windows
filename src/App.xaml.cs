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

        // 隐藏自检入口：HenanLiveTV.exe --check-online-source
        if (e.Args.Contains("--check-online-source", StringComparer.OrdinalIgnoreCase))
        {
            _ = SelfCheckOnlineAsync();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private static async Task SelfCheckOnlineAsync()
    {
        try
        {
            var ua = SettingsStore.Current.EffectiveUserAgent;
            var items = await OnlineSource.FetchManifestAsync(ua);
            if (items == null)
            {
                Logger.Info("[自检] 清单获取失败");
                Current.Shutdown(2);
                return;
            }
            Logger.Info("[自检] 清单获取成功，共 " + items.Count + " 项");

            var store = new SourceStore();
            foreach (var item in items)
            {
                var text = await OnlineSource.DownloadAsync(item, ua);
                if (text == null)
                {
                    Logger.Info("[自检] " + item.Key + " 下载失败");
                    continue;
                }
                var parsed = M3uParser.Parse(text, item.Name, "online_" + item.Key);
                Logger.Info("[自检] " + item.Key + " 解析 " + parsed.Channels.Count + " 个频道（" + parsed.Format + "）");
                if (parsed.Channels.Count > 0)
                {
                    OnlineSource.Save(item, text);
                    var def = store.UpsertFileSource("online_" + item.Key, item.Name,
                        OnlineSource.LocalNameOf(item));
                    Logger.Info("[自检] 已注册源 " + def.Id + " / " + def.Name + " / " + def.Kind);
                }
            }

            var result = await store.LoadAllAsync(ua);
            Logger.Info("[自检] 全部源共 " + result.Channels.Count + " 个频道");
            foreach (var one in result.Results)
            {
                Logger.Info("[自检] " + one.Def.Name + "（" + one.Def.TypeLabel + "）：" + one.StatusText);
            }
            Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            Logger.Error("[自检] 异常", ex);
            Current.Shutdown(1);
        }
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
