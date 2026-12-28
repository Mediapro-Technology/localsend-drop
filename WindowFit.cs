using System.Runtime.InteropServices;

namespace LocalSendDrop;

/// <summary>A screen as a window sees it: its area, the part the taskbar leaves free, and its scale (96 = 100%).</summary>
readonly record struct ScreenInfo(Rectangle Bounds, Rectangle Work, int Dpi)
{
    /// <summary>Tests and --window-check put a pretend screen here, so any size and scale can be tried on any PC.</summary>
    internal static Func<Point, ScreenInfo>? Pretend;

    /// <summary>The screen the pointer is on: where a window or menu you asked for opens.</summary>
    public static ScreenInfo UnderPointer => At(Pointer());
    /// <summary>Where the pointer is; --window-check puts it elsewhere without moving yours.</summary>
    internal static Func<Point> Pointer = () => Cursor.Position;

    /// <summary>The screen under (or nearest to) a point.</summary>
    public static ScreenInfo At(Point p) => Pretend?.Invoke(p) ?? Read(MonitorFromPoint(new POINT { X = p.X, Y = p.Y }, Nearest));

    /// <summary>The screen that holds most of a rectangle (or is nearest to it).</summary>
    public static ScreenInfo At(Rectangle r)
    {
        if (Pretend != null) return Pretend(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
        var n = new RECT { L = r.Left, T = r.Top, R = r.Right, B = r.Bottom };
        return Read(MonitorFromRect(ref n, Nearest));
    }

    /// <summary>The screen the drop zone is on.</summary>
    public static ScreenInfo DropZone
    {
        get
        {
            var b = Settings.Current.TargetScreen?.Bounds ?? Rectangle.Empty;
            return At(new Point(b.Left + b.Width / 2, b.Top + b.Height / 2));
        }
    }

    // Asked fresh every time: WinForms' Screen can still hold the old working area just after a change.
    static ScreenInfo Read(IntPtr monitor)
    {
        var mi = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref mi))
        {
            var s = Screen.PrimaryScreen;
            return s != null ? new(s.Bounds, s.WorkingArea, 96) : new(new(0, 0, 1024, 768), new(0, 0, 1024, 768), 96);
        }
        var dpi = GetDpiForMonitor(monitor, 0, out var x, out _) == 0 ? (int)x : 96;
        return new(mi.Monitor.ToRectangle(), mi.Work.ToRectangle(), dpi);
    }

    const int Nearest = 2;
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(L, T, R, B); }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, int flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
}

/// <summary>Where a window goes and how big it is. Plain sums, no window needed.</summary>
static class WindowFit
{
    /// <summary>Scales outside this range are not real (Windows offers 100 to 500%); half size is the least that can be read.</summary>
    public const int SmallestDpi = 48, LargestDpi = 960;

    public static int Scale(int v, int dpi) => (int)Math.Round(v * dpi / 96.0);

    /// <summary>The space a window may take: the working area less a gap on every side (no gap if there's no room for one).</summary>
    public static Size Room(Rectangle work, int gap) => new(
        work.Width > 4 * gap ? work.Width - 2 * gap : Math.Max(1, work.Width),
        work.Height > 4 * gap ? work.Height - 2 * gap : Math.Max(1, work.Height));

    /// <summary>
    /// The scale and size for a window on a screen: the screen's own scale, unless the least the window needs
    /// is more than the room there is; then it is drawn smaller, so nothing is ever cut off.
    /// </summary>
    /// <param name="gap">Space to keep around it, in 96-dpi pixels.</param>
    /// <param name="wanted">The size it needs at a scale, given the room.</param>
    public static (int Dpi, Size Size) Solve(ScreenInfo s, int gap, Func<int, Size, Size> wanted)
    {
        var dpi = s.Dpi <= 0 ? 96 : Math.Clamp(s.Dpi, SmallestDpi, LargestDpi);
        for (var tries = 0; ; tries++)
        {
            var room = Room(s.Work, Scale(gap, dpi));
            var size = wanted(dpi, room);
            if ((size.Width <= room.Width && size.Height <= room.Height) || dpi == SmallestDpi || tries == 20)
                return (dpi, new Size(Math.Clamp(size.Width, 1, room.Width), Math.Clamp(size.Height, 1, room.Height)));
            var ratio = Math.Min((double)room.Width / size.Width, (double)room.Height / size.Height);
            dpi = Math.Max(SmallestDpi, Math.Min(dpi - 1, (int)(dpi * ratio)));
        }
    }

    /// <summary>The rectangle moved (and, if it must, shrunk) so that all of it is in the working area.</summary>
    public static Rectangle Inside(Rectangle window, Rectangle work)
    {
        var w = Math.Clamp(window.Width, 1, Math.Max(1, work.Width));
        var h = Math.Clamp(window.Height, 1, Math.Max(1, work.Height));
        return new(Math.Clamp(window.X, work.Left, Math.Max(work.Left, work.Right - w)),
            Math.Clamp(window.Y, work.Top, Math.Max(work.Top, work.Bottom - h)), w, h);
    }

    public static Point Centre(Size size, Rectangle work) =>
        new(work.Left + (work.Width - size.Width) / 2, work.Top + (work.Height - size.Height) / 2);
}

/// <summary>
/// A window that keeps exactly the place and size it is given. When a window changes to another scale, WinForms answers
/// Windows with the size it had cached and then applies that. If the change comes in the middle of a resize, the cached
/// size is the old one and the resize is undone: that is how Settings became a 300x300 stub. Here it is never applied.
/// </summary>
class ExactForm : Form
{
    /// <summary>The size last given to <see cref="PlaceAt"/>.</summary>
    protected Size Given { get; private set; }
    protected bool Placing { get; private set; }

    protected Rectangle Actual => IsHandleCreated && GetWindowRect(Handle, out var r) ? Rectangle.FromLTRB(r.L, r.T, r.R, r.B) : Bounds;

    /// <summary>Moves and sizes the window in one go, whatever screen it is on now.</summary>
    public void PlaceAt(Rectangle r)
    {
        Given = r.Size;
        if (!IsHandleCreated || WindowState != FormWindowState.Normal) { Bounds = r; return; }
        var outer = Placing;
        Placing = true;
        try
        {
            for (var tries = 0; tries < 3 && Actual != r; tries++)
                SetWindowPos(Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, 0x0004 | 0x0010 | 0x0200);   // NOZORDER | NOACTIVATE | NOOWNERZORDER
            if (Actual != r) Diag.Log($"{GetType().Name}: asked for {r}, Windows made it {Actual}");
        }
        finally { Placing = outer; }
    }

    protected override bool OnGetDpiScaledSize(int deviceDpiOld, int deviceDpiNew, ref Size desiredSize)
    {
        if (WindowState != FormWindowState.Normal) return base.OnGetDpiScaledSize(deviceDpiOld, deviceDpiNew, ref desiredSize);
        desiredSize = Actual.Size;   // as it is on screen now, not as WinForms remembers it
        return true;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        if (WindowState == FormWindowState.Normal) e.Cancel = true;   // never take the suggested size
        base.OnDpiChanged(e);
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>
/// The base of every window with something in it. The rule it keeps: a window has one scale (<see cref="Dpi"/>); its size,
/// layout, drawing and fonts all come from that, and it only changes here, together with a new layout. The window
/// is always whole inside the working area when it opens, when its screen or scale changes, and when a screen goes away.
/// </summary>
abstract class ScaledForm : ExactForm
{
    int _dpi;                     // 0 until it's first placed
    ScreenInfo _fitFor;
    FormWindowState _state;
    bool _fitting, _dragged, _rescaledInDrag;
    System.Windows.Forms.Timer? _settle;
    int _checks, _repairs;
    long _repairsSince;

    /// <summary>The window's scale (96 = 100%): the screen's, or less when the screen is too small for the window.</summary>
    public int Dpi => _dpi > 0 ? _dpi : DeviceDpi;
    protected int S(int v) => WindowFit.Scale(v, Dpi);

    /// <summary>The size it needs at the current scale. More than the room means: draw it smaller.</summary>
    protected virtual Size Wanted(Size room) => Size;
    /// <summary>Places what's in it; the window already has its size and scale.</summary>
    protected virtual void LayOut() { }
    /// <summary>The screen it opens on.</summary>
    protected virtual ScreenInfo HomeScreen => ScreenInfo.UnderPointer;
    /// <summary>Its usual place on a screen.</summary>
    protected virtual Point PlaceOn(ScreenInfo s, Size size) => WindowFit.Centre(size, s.Work);
    /// <summary>Space kept around it, in 96-dpi pixels.</summary>
    protected virtual int Gap => 24;
    /// <summary>True if the user may change its size.</summary>
    protected virtual bool Resizable => false;
    /// <summary>True if it always goes back to its usual place on its own screen.</summary>
    protected virtual bool Pinned => false;
    /// <summary>The part of a screen it must stay in.</summary>
    protected virtual Rectangle Allowed(ScreenInfo s) => s.Work;
    /// <summary>The same, of the screen it's on now.</summary>
    internal Rectangle AllowedNow => Allowed(Pinned ? HomeScreen : ScreenInfo.At(Actual));

    /// <summary>Finds the scale and size for a screen and switches the window to that scale.</summary>
    protected Size Solve(ScreenInfo s, int gap, Func<Size, Size> wanted)
    {
        _fitFor = s;
        var (dpi, size) = WindowFit.Solve(s, gap, (dpi, room) => { _dpi = dpi; return wanted(room); });
        _dpi = dpi;
        return size;
    }

    /// <summary>Makes the window right for a screen: scale, size, place, layout.</summary>
    /// <param name="at">Where to keep its corner; null puts it in its usual place.</param>
    protected virtual void Refit(ScreenInfo s, Point? at)
    {
        if (_fitting) return;
        _fitting = true;
        try
        {
            var size = Solve(s, Gap, Wanted);
            var r = new Rectangle(at ?? PlaceOn(s, size), size);
            if (!_dragged) r = WindowFit.Inside(r, s.Work);   // while it's being dragged it stays under the pointer
            r.Offset(0, Effects.SlideOffset(this));
            PlaceAt(r);
            LayOut();
            Rescaled(this);
        }
        finally { _fitting = false; }
        Invalidate(true);
    }

    /// <summary>Tells everything drawn in the window that the scale may have changed.</summary>
    protected static void Rescaled(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c is Drawn d) d.ScaleChanged();
            Rescaled(c);
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Refit(HomeScreen, null);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Settle(); }

    protected override bool OnGetDpiScaledSize(int deviceDpiOld, int deviceDpiNew, ref Size desiredSize)
    {
        if (!base.OnGetDpiScaledSize(deviceDpiOld, deviceDpiNew, ref desiredSize)) return false;
        // Dragged to another screen: say how big it will be there, so Windows keeps it under the pointer.
        if (_dragged && !Resizable && deviceDpiOld > 0)
            desiredSize = new((int)((long)desiredSize.Width * deviceDpiNew / deviceDpiOld), (int)((long)desiredSize.Height * deviceDpiNew / deviceDpiOld));
        return true;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (_fitting || Placing || _dpi == 0 || WindowState != FormWindowState.Normal) return;
        _rescaledInDrag |= _dragged;
        if (Pinned) Refit(HomeScreen, null);
        else Refit(ScreenInfo.At(e.SuggestedRectangle) with { Dpi = e.DeviceDpiNew }, e.SuggestedRectangle.Location);
        Settle();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        var back = _state != FormWindowState.Normal && WindowState == FormWindowState.Normal;   // screens can have changed while it was away
        _state = WindowState;
        if (_fitting || Placing || _dpi == 0 || !Visible || WindowState != FormWindowState.Normal) return;
        if (back || (!Resizable && Size != Given)) Settle();   // not resizable, yet something changed its size: put it right
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        switch (m.Msg)
        {
            case 0x0231: _dragged = true; break;                             // WM_ENTERSIZEMOVE
            case 0x0232:                                                     // WM_EXITSIZEMOVE
                _dragged = false;
                _checks = 0;   // you put it here: a check still to come must not pull it back
                if (_rescaledInDrag) { _rescaledInDrag = false; Refit(ScreenInfo.At(Actual), Actual.Location); }
                break;
            case 0x007E: Settle(); break;                                    // WM_DISPLAYCHANGE
            case 0x001A when m.WParam == 0x2F: Settle(); break;              // WM_SETTINGCHANGE, SPI_SETWORKAREA
        }
    }

    /// <summary>
    /// Checks the window a few times over the next two seconds (Windows moves windows about for a while after
    /// a screen comes or goes) and puts it right if it no longer fits its screen.
    /// </summary>
    void Settle()
    {
        if (!IsHandleCreated || IsDisposed) return;
        _checks = 5;
        if (_settle == null)
        {
            _settle = new() { Interval = 400 };
            _settle.Tick += (_, _) => { if (_checks-- > 0) Check(); else _settle.Stop(); };
        }
        _settle.Start();
    }

    void Check()
    {
        if (IsDisposed || !Visible || _dragged || _dpi == 0 || WindowState != FormWindowState.Normal) return;
        if (Effects.SlideOffset(this) != 0) return;   // still sliding into place
        var r = Actual;
        var s = Pinned ? HomeScreen : ScreenInfo.At(r);
        // A window with a frame sticks out by its invisible border when it's snapped to a side.
        var seen = Resizable ? Rectangle.Inflate(r, -S(9), -S(9)) : r;
        if (s.Dpi == _fitFor.Dpi && s.Work == _fitFor.Work && (Resizable || r.Size == Given) && Allowed(s).Contains(seen)) return;
        // Another program that keeps resizing it back must not turn this into a tug-of-war.
        if (Environment.TickCount64 - _repairsSince > 10_000) { _repairsSince = Environment.TickCount64; _repairs = 0; }
        if (++_repairs > 5) return;
        Diag.Log($"{GetType().Name} was {r} on {s.Work} at {s.Dpi * 100 / 96}%, wanted {Given}: put right");
        Refit(s, Pinned ? null : r.Location);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _settle?.Dispose();
        base.Dispose(disposing);
    }
}
