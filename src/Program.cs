// Entry point. One process at a time, in one of two forms:
//   --tray : small background process (no WPF loaded)
//   window : the full UI; closing it hands back to a fresh background process, which frees its memory.
// --quit asks the running one to exit; the installer uses it.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Pd200x;

static class Program
{
    const string MutexName = "DanonoMic.Running", ShowEventName = "DanonoMic.Show", QuitEventName = "DanonoMic.Quit";

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2)
        {
            if (args[0] == "--selftest") return SelfTest.Run(args[1]);
            if (args[0] == "--mictest") return MicTest.Run(args[1]);
            if (args[0] == "--shot") return UiApp.Shot(args[1], false);
            if (args[0] == "--shotgeneric") return UiApp.Shot(args[1], true);
            if (args[0] == "--apptest") return AppTest.Run(args[1]);
        }
        if (args.Length == 3 && args[0] == "--updatetest") return UpdateTest.Run(args[1], args[2]);
        if (args.Contains("--quit")) return QuitRunning();

        bool tray = args.Contains("--tray"), handover = args.Contains("--handover");
        var mutex = new Mutex(false, MutexName);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        using var quit = new EventWaitHandle(false, EventResetMode.ManualReset, QuitEventName);
        bool mine;
        try { mine = mutex.WaitOne(handover ? 10000 : 0); }
        catch (AbandonedMutexException) { mine = true; }
        if (!mine) { if (!tray) show.Set(); return 0; }

        if (Mutex.TryOpenExisting("PD200XControl.v2", out var old))
        {
            old.Dispose();
            Native.MessageBox(IntPtr.Zero, "舊版「PD200X 控制台」還在執行。\n請先在右下角系統匣的圖示按右鍵 →「結束」，再開啟 Danono Mic。",
                "Danono Mic", 0x30);
            mutex.ReleaseMutex();
            return 1;
        }

        // Later, because after an update the installer that started this process is still running.
        _ = System.Threading.Tasks.Task.Delay(30_000).ContinueWith(_ => Update.Cleanup());

        string? next;
        try { next = tray ? RunBackground(show, quit) : UiApp.Run(show, quit); }
        catch (Exception e)
        {
            Log.Write(e);
            Native.MessageBox(IntPtr.Zero, "發生錯誤：" + e.Message, "Danono Mic", 0x10);
            return 1;
        }
        finally { mutex.ReleaseMutex(); }

        if (next != null && !quit.WaitOne(0) && Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, next + " --handover") { UseShellExecute = false })?.Dispose();
        return 0;
    }

    static int QuitRunning()
    {
        if (!EventWaitHandle.TryOpenExisting(QuitEventName, out var quit)) return 0;
        using (quit)
        {
            quit.Set();
            using var mutex = new Mutex(false, MutexName);
            try { if (!mutex.WaitOne(10000)) return 1; }
            catch (AbandonedMutexException) { }
            mutex.ReleaseMutex();
            Thread.Sleep(300); // let the files be released
        }
        return 0;
    }

    /// Returns the arguments of the process that should take over, or null to stop.
    static string? RunBackground(EventWaitHandle show, EventWaitHandle quit)
    {
        using var window = new MessageWindow();
        SynchronizationContext.SetSynchronizationContext(window);
        using var controller = new Controller();
        string? next = null;
        void Open() { next = "--ui"; Native.PostQuitMessage(0); }
        using var host = new Host(controller, window, Open, () => Native.PostQuitMessage(0));
        var showing = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => window.Post(_ => Open(), null), null, -1, false);
        var quitting = ThreadPool.RegisterWaitForSingleObject(quit,
            (_, _) => window.Post(_ => { next = null; Native.PostQuitMessage(0); }, null), null, -1, true);
        MessageWindow.Loop();
        showing.Unregister(null);
        quitting.Unregister(null);
        if (next == null) host.ReleasePushToTalk();
        return next;
    }
}
