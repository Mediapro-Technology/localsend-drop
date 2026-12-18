using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LocalSendDrop;

/// <summary>
/// Leaves a trail when the app freezes or dies. Until now an unhandled exception on a background
/// thread ended the process with no trace, and a frozen window left nothing to look at.
///  - crash.log: every unhandled exception (UI thread, background threads, unobserved tasks).
///  - A UI exception no longer ends the app: it is logged and the app carries on.
///  - Hang watch: if the UI thread doesn't answer for 8 s, a small memory dump goes to hangs\
///    (the UI thread's stack shows where it is stuck) and a line goes to crash.log. Keeps the last 3.
/// </summary>
static class Diag
{
    static readonly object Lock = new();
    static string LogPath => Path.Combine(Identity.DataDir, "crash.log");

    static string _last = "";
    static long _lastAt;
    static int _repeats;

    public static void Log(string text)
    {
        lock (Lock)
        {
            // The same error on every tick would roll the file over in seconds and bury the first one.
            if (text == _last && Environment.TickCount64 - _lastAt < 5000) { _repeats++; return; }
            if (_repeats > 0) { Append($"(the line above repeated {_repeats} more times)"); _repeats = 0; }
            _last = text;
            _lastAt = Environment.TickCount64;
            Append(text);
        }
    }

    static void Append(string text)
    {
        try
        {
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > 512 * 1024) File.Move(LogPath, LogPath + ".old", true);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {text}{Environment.NewLine}");
        }
        catch { }
    }

    /// <summary>Call once at start, before any window exists.</summary>
    public static void Install()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log($"UI thread exception: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log($"Unhandled exception{(e.IsTerminating ? " (ending the app)" : "")}: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => { Log($"Unobserved task exception: {e.Exception}"); e.SetObserved(); };
    }

    /// <summary>Starts the hang watch. <paramref name="ui"/> is any control whose handle exists (its thread is the UI thread).</summary>
    public static void WatchHangs(Control ui)
    {
        var answered = Environment.TickCount64;
        var thread = new Thread(() =>
        {
            var reported = false;
            while (true)
            {
                Thread.Sleep(2000);
                if (ui.IsDisposed) return;
                try { ui.BeginInvoke(() => answered = Environment.TickCount64); } catch { return; }
                var silent = Environment.TickCount64 - Volatile.Read(ref answered);
                if (silent < 8000) { reported = false; continue; }
                if (reported) continue;   // one dump per freeze
                reported = true;
                Log($"The window has not answered for {silent / 1000} s; saved {DumpHang(Path.Combine(Identity.DataDir, "hangs"))} (a dump holds the app's memory, keys included: don't share it)");
            }
        }) { IsBackground = true, Name = "Hang watch" };
        thread.Start();
    }

    /// <summary>Writes a memory dump of this process into <paramref name="dir"/>, keeping the newest 3. The path, or why not.</summary>
    internal static string DumpHang(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var old in new DirectoryInfo(dir).GetFiles("*.dmp").OrderByDescending(f => f.LastWriteTimeUtc).Skip(2)) old.Delete();   // the new one makes 3
            var path = Path.Combine(dir, $"hang-{DateTime.Now:yyyyMMdd-HHmmss}.dmp");
            using var file = File.Create(path);
            using var p = Process.GetCurrentProcess();
            // MiniDumpWithThreadInfo | MiniDumpWithIndirectlyReferencedMemory: small, keeps every thread's stack.
            var ok = MiniDumpWriteDump(p.Handle, (uint)p.Id, file.SafeFileHandle.DangerousGetHandle(), 0x1000 | 0x40, 0, 0, 0);
            return ok ? path : $"nothing (MiniDumpWriteDump error {Marshal.GetLastWin32Error()})";
        }
        catch (Exception e) { return $"nothing ({e.Message})"; }
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool MiniDumpWriteDump(IntPtr process, uint pid, IntPtr file, int type, IntPtr exception, IntPtr user, IntPtr callback);
}
