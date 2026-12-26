using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LocalSendDrop;

/// <summary>
/// Ctrl+Alt+S sends whatever was copied (files, an image, text); Ctrl+Alt+Shift+S
/// opens Windows' screen snip and sends the result. Both open the panel with the
/// item in hand, waiting for a device.
/// </summary>
static class Clip
{
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalSendDrop", "Captures");

    public static void SendClipboard(DropPanel panel, Action<string, bool> notify)
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
                panel.ShowShare(Clipboard.GetFileDropList().Cast<string>().ToList());
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
                panel.ShowShare([Save(image, "Copied image")]);
            else if (Clipboard.ContainsText())
                panel.ShowShareText(Clipboard.GetText());
            else
                notify("Nothing to send. Copy a file, an image or some text first.", true);
        }
        catch (ExternalException) { notify("Another app is using the clipboard. Try again.", true); }
    }

    public static async void Screenshot(DropPanel panel, Action<string, bool> notify)
    {
        var before = GetClipboardSequenceNumber();
        try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); }
        catch { notify("Windows' screen snip isn't available on this PC.", true); return; }

        // The snip lands on the clipboard; wait up to a minute for it.
        for (var waited = 0; waited < 60_000; waited += 300)
        {
            await Task.Delay(300);
            if (GetClipboardSequenceNumber() == before) continue;
            try
            {
                if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
                {
                    panel.ShowShare([Save(image, "Screenshot")]);
                    return;
                }
            }
            catch (ExternalException) { }
        }
    }

    static string Save(Image image, string name)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, $"{name} {DateTime.Now:yyyy-MM-dd HHmmss}.png");
        image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        return path;
    }

    // ---- following the pointer to a paired PC ----

    static uint _synced;

    // The clipboard is shared with every app: one that holds it open, or is slow to hand over what it
    // copied, used to freeze our window. Sync work runs on its own STA thread instead. Only the newest
    // request each way matters, so a stuck clipboard leaves at most one of each waiting, never a backlog.
    static byte[]? _in;                 // what the other PC copied last, not yet applied
    static readonly System.Collections.Concurrent.ConcurrentQueue<Action<byte[]>> _out = new();   // links waiting for our clipboard
    static readonly AutoResetEvent _wake = new(false);

    static Clip()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                _wake.WaitOne();
                if (Interlocked.Exchange(ref _in, null) is { } m)
                    try { FromSync(m); } catch (Exception e) { Diag.Log($"clipboard sync in: {e}"); }
                if (!_out.IsEmpty)
                {
                    // Read the clipboard once and hand it to every link that asked since.
                    List<Action<byte[]>> to = [];
                    while (_out.TryDequeue(out var s)) to.Add(s);
                    byte[]? o = null;
                    try { o = ForSync(); } catch (Exception e) { Diag.Log($"clipboard sync out: {e}"); }
                    if (o != null)
                        foreach (var send in to)
                            try { send(o); } catch (Exception e) { Diag.Log($"clipboard sync out: {e}"); }
                }
            }
        }) { IsBackground = true, Name = "Clipboard sync" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Sends what was copied here, if it changed, through <paramref name="send"/>. Returns at once.</summary>
    public static void SyncOut(Action<byte[]> send)
    {
        _out.Enqueue(send);
        while (_out.Count > 16) _out.TryDequeue(out _);   // a stuck clipboard can't grow it: the oldest go
        _wake.Set();
    }

    /// <summary>Puts what the other PC copied on this clipboard (replacing one not yet applied). Returns at once.</summary>
    public static void SyncIn(byte[] m) { Volatile.Write(ref _in, m); _wake.Set(); }

    /// <summary>
    /// Clipboard thread. The clipboard as a crossing message, if it changed since we last
    /// sent or received one. Text and images; files stay behind.
    /// </summary>
    internal static byte[]? ForSync()
    {
        var seq = GetClipboardSequenceNumber();
        if (seq == _synced) return null;
        _synced = seq;
        try
        {
            if (Clipboard.ContainsText())
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(Clipboard.GetText());
                return bytes.Length <= 4 * 1024 * 1024 ? KvmWire.WithPayload(KvmMsg.ClipText, bytes) : null;
            }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                using (image)
                using (var ms = new MemoryStream())
                {
                    image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    return ms.Length <= 16 * 1024 * 1024 ? KvmWire.WithPayload(KvmMsg.ClipImage, ms.ToArray()) : null;
                }
            }
        }
        catch (Exception e)
        {
            _synced = 0;   // couldn't read it (another app has it open, or a bad image): try again next time
            if (e is not ExternalException) Diag.Log($"clipboard read: {e.Message}");
        }
        return null;
    }

    /// <summary>Clipboard thread. Puts what the other PC copied on this clipboard.</summary>
    internal static void FromSync(byte[] m)
    {
        try
        {
            if ((KvmMsg)m[0] == KvmMsg.ClipText) Clipboard.SetText(System.Text.Encoding.UTF8.GetString(m, 1, m.Length - 1));
            else if ((KvmMsg)m[0] == KvmMsg.ClipImage)
            {
                using var ms = new MemoryStream(m, 1, m.Length - 1);
                using var image = Image.FromStream(ms);
                Clipboard.SetImage(image);
            }
            _synced = GetClipboardSequenceNumber();   // don't send it straight back
        }
        catch (Exception e) when (e is ExternalException or ArgumentException)
        {
            Diag.Log($"clipboard: couldn't put what the other PC copied here ({e.Message})");
        }
    }

    /// <summary>Captures are only needed until they're sent; keep a day's worth.</summary>
    public static void CleanUp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Folder))
                if (DateTime.Now - File.GetCreationTime(f) > TimeSpan.FromDays(1)) File.Delete(f);
        }
        catch { }
    }
}
