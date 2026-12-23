// The window process. Closing the window ends it and starts the small background process.
using System;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pd200x;

static class UiApp
{
    static Application NewApp()
    {
        // Drawing a settings window on the CPU avoids loading the graphics driver into this process.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new Application { ThemeMode = ThemeMode.Dark, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Glass.AddStyles(app);
        // Code that awaits before Run() must still resume on the UI thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Write(e.Exception);
            MessageBox.Show("發生錯誤：" + e.Exception.Message, "Danono Mic");
            e.Handled = true;
        };
        return app;
    }

    /// Returns the arguments of the process that should take over, or null to stop.
    public static string? Run(EventWaitHandle show, EventWaitHandle quit)
    {
        var app = NewApp();
        using var messages = new MessageWindow();
        using var controller = new Controller();
        var window = new MainWindow(controller);
        string? next = null;
        bool quitting = false;

        void Quit(string? then)
        {
            if (quitting) return;
            quitting = true;
            next = then;
            app.Dispatcher.BeginInvoke(() => app.Shutdown());
        }
        void Open()
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
        }

        using var host = new Host(controller, messages, Open, () => Quit(null));
        window.Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"));
        window.RestartRequested += () => Quit("--ui");
        window.QuitRequested += () => Quit(null);
        window.Closing += (_, e) =>
        {
            if (quitting) return;
            e.Cancel = true;
            Quit(controller.Cfg.CloseToTray ? "--tray" : null);
        };
        app.SessionEnding += (_, _) => quitting = true;
        var waiter = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(Open), null, -1, false);

        var quitting2 = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(() => Quit(null)), null, -1, true);

        Open();
        app.Run();
        waiter.Unregister(null);
        quitting2.Unregister(null);
        if (next == null) host.ReleasePushToTalk();
        return next;
    }

    /// Developer check: renders each page and captures the real window. Never changes a setting.
    public static int Shot(string folder, bool generic)
    {
        var app = NewApp();
        using var controller = new Controller(readOnly: true, noHid: generic);
        var window = new MainWindow(controller) { Topmost = true };
        window.Show();
        window.Activate();
        app.Dispatcher.BeginInvoke(async () =>
        {
            await System.Threading.Tasks.Task.Delay(2500);
            await window.SaveShots(folder);
            app.Shutdown(controller.Ready ? 0 : 2);
        });
        return app.Run();
    }
}
