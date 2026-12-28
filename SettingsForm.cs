using System.Runtime.InteropServices;

namespace LocalSendDrop;

/// <summary>Settings, laid out like the Windows 11 Settings app: sections of cards.</summary>
sealed class SettingsForm : ScaledForm
{
    static readonly (string Key, string Title, string Sub)[] Modes =
    [
        ("ask", "Ask every time", "A notification lets you accept or decline"),
        ("known", "Accept from devices I've accepted before", "Ask the first time, then accept automatically"),
        ("all", "Accept everything", "Anyone on this network can send you files"),
    ];

    static readonly (Ui.Look Look, string Title, string Sub)[] Looks =
    [
        (Ui.Look.Windows11, "Windows 11", "Rounded, light or dark, your accent colour"),
        (Ui.Look.Windows10, "Windows 10", "Square, flat and quiet"),
        (Ui.Look.Glass, "Glass", "Frosted see-through panels and smooth animations"),
    ];

    static readonly (string Key, string Title, string Sub)[] Zones =
    [
        ("Strip", "Thin strip", "A slim line along the corner"),
        ("Mouth", "Little mouth", "Opens wide when you bring a file, and gobbles what you send"),
    ];

    readonly List<RadioRow> _zones = [];
    static readonly (int Ms, string Title, string Sub)[] Delays =
    [
        (0, "Right away", "The panel opens as soon as a file arrives"),
        (300, "After 0.3 seconds", "Quick drops go on the shelf"),
        (600, "After 0.6 seconds", "Default"),
        (1000, "After 1 second", "More time to toss several files onto the shelf"),
    ];
    readonly List<RadioRow> _delays = [];
    readonly ScrollPanel _scroll = new();
    readonly List<RadioRow> _looks = [];
    readonly Ui.Look _originalLook = Ui.Style;
    readonly TextField _name = new();
    readonly PillButton _browse = new("Browse");
    readonly List<RadioRow> _modes = [];
    readonly CornerPicker _corner = new();
    readonly ToggleSwitch _sound = new(), _autostart = new(), _update = new(), _quiet = new(), _admin = new();
    readonly LayoutEditor _layout = new();
    readonly PcList _pcs = new();
    readonly System.Windows.Forms.Timer _pcTimer = new() { Interval = 2000 };
    readonly PcAccess? _pcAccess;
    string _sizeFor = "";   // the PC whose size the box shows
    readonly ToggleSwitch _shortcut = new(), _corners = new(), _notch = new(), _glow = new(), _arrival = new(), _hideIdle = new(), _reverse = new();
    readonly TextField _resistance = new(), _pointer = new(), _scrollSpeed = new(), _peerSize = new();
    bool _reflecting;
    readonly PillButton _forget = new("Forget");
    readonly PillButton _install = new("Install", primary: true);
    readonly PillButton _checkUpdates = new("Check for updates");
    readonly PillButton _save = new("Save", primary: true);
    readonly PillButton _cancel = new("Cancel");
    readonly Card _folderCard;
    readonly Func<Task<bool>> _installAction;
    string _folder;
    Rectangle _close;
    bool _closeHot;

    /// <param name="checkUpdates">Checks for (and installs) an update, reporting progress text.</param>
    public SettingsForm(bool autostart, Func<Task<bool>> install, Func<Action<string>, Task> checkUpdates, PcAccess? pcs = null)
    {
        var s = Settings.Current;
        _pcAccess = pcs;
        _installAction = install;
        Text = "LocalSend Drop settings";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        BackColor = Ui.Base;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        _name.Text = s.Alias ?? Environment.MachineName;
        _name.MaxLength = 40;
        _folder = s.SaveDir is { Length: > 0 } d ? d : Settings.DefaultSaveDir;
        foreach (var m in Modes)
        {
            var row = new RadioRow(m.Title, m.Sub) { Selected = m.Key == s.ReceiveMode };
            row.Click += (_, _) => { foreach (var r in _modes) r.Selected = r == row; };
            _modes.Add(row);
        }
        if (!_modes.Any(r => r.Selected)) _modes[0].Selected = true;
        _corner.Corner = s.Corner;
        _corner.Monitor = s.Monitor;
        _sound.Checked = s.Sound;
        _autostart.Checked = autostart;
        _update.Checked = s.AutoUpdate;
        _quiet.Checked = s.DoNotDisturb;
        _admin.Checked = s.AdminHelper;
        _forget.Click += (_, _) => { ForgetTrusted = true; _forget.Enabled = false; _forget.Text = "Forgotten"; };
        _install.Click += async (_, _) =>
        {
            _install.Enabled = false;
            _install.Text = "Installing…";
            if (await _installAction()) { DialogResult = DialogResult.Cancel; return; }
            _install.Enabled = true;
            _install.Text = "Try again";
        };
        _save.Click += (_, _) => TrySave();
        _cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; };
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };

        // Sections and cards
        _scroll.Add(new SectionHeader("This PC"));
        _scroll.Add(new Card("Name", "How this PC appears to other devices", right: _name, rightWidth: 240));
        _scroll.Add(_folderCard = new Card("Save received files in", _folder, right: _browse, rightWidth: 96));
        _browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { SelectedPath = _folder, Description = "Save received files in" };
            if (dlg.ShowDialog(this) == DialogResult.OK) { _folder = dlg.SelectedPath; _folderCard.Description = _folder; }
        };

        _scroll.Add(new SectionHeader("Receiving"));
        _scroll.Add(new Card("When someone sends you files", null, below: [.. _modes]));
        _scroll.Add(new Card("Do not disturb", "Decline incoming files. Recent shows who tried.", right: _quiet, rightWidth: 84));
        var trusted = s.Trusted.Count;
        if (trusted > 0)
            _scroll.Add(new Card("Trusted devices",
                $"{trusted} device{(trusted == 1 ? "" : "s")} you've accepted files from", right: _forget, rightWidth: 96));

        _scroll.Add(new SectionHeader("Drop zone"));
        _scroll.Add(new Card(Screen.AllScreens.Length > 1 ? "Monitor and corner" : "Corner",
            "Select a corner to move the drop zone there", below: [_corner]));
        foreach (var z in Zones)
        {
            var row = new RadioRow(z.Title, z.Sub) { Selected = z.Key == s.ZoneStyle };
            row.Click += (_, _) => { foreach (var r in _zones) r.Selected = r == row; };
            _zones.Add(row);
        }
        _scroll.Add(new Card("Style", "How the corner looks while the panel is closed", below: [.. _zones]));
        var current = Delays.MinBy(x => Math.Abs(x.Ms - s.OpenDelay));
        foreach (var delay in Delays)
        {
            var row = new RadioRow(delay.Title, delay.Sub) { Selected = delay.Ms == current.Ms };
            row.Click += (_, _) => { foreach (var r in _delays) r.Selected = r == row; };
            _delays.Add(row);
        }
        _scroll.Add(new Card("Open the panel", "When you hold a file at the drop zone. Drop it sooner and it goes on the shelf.", below: [.. _delays]));

        _scroll.Add(new SectionHeader("Shortcuts"));
        static string Key(string keys, bool ok) => ok ? keys : $"{keys} (another app is using it)";
        _scroll.Add(new Card("Send what you copied", Key("Ctrl + Alt + S", Program.Shortcuts.Clipboard)));
        _scroll.Add(new Card("Send a screenshot", Key("Ctrl + Alt + Shift + S", Program.Shortcuts.Screenshot)));

        _scroll.Add(new SectionHeader("Look"));
        foreach (var l in Looks)
        {
            var row = new RadioRow(l.Title, l.Sub) { Selected = l.Look == Ui.Style };
            row.Click += (_, _) =>
            {
                foreach (var r in _looks) r.Selected = r == row;
                Ui.SetStyle(l.Look);   // preview straight away; Cancel puts it back
            };
            _looks.Add(row);
        }
        _scroll.Add(new Card("Theme", null, below: [.. _looks]));

        _scroll.Add(new SectionHeader("Mouse and keyboard"));
        if (pcs != null)
        {
            _scroll.Add(new Card("PCs", "Pair a PC to share this mouse and keyboard with it", below: [_pcs]));
            _pcs.Pair += d => { TopMost = false; pcs.Pair(d); };   // the pairing windows come up over Settings
            Activated += (_, _) => TopMost = true;                 // back on top once you return to it
            _pcs.Unpair += (fp, d) => { pcs.Unpair(fp, d); RefreshPcs(); };
            _pcTimer.Tick += (_, _) => RefreshPcs();
            RefreshPcs();
            _pcTimer.Start();
        }
        _scroll.Add(new Card("Arrange screens",
            "Drag the other PC's screens next to yours. The pointer crosses where they touch, and the same on both PCs.", below: [_layout]));
        _scroll.Add(new Card("Size of the other PC's screens (percent)",
            "Bigger or smaller in Arrange screens, so they line up with yours. 133 makes a 1080p screen as tall as a 1440p one.",
            right: _peerSize, rightWidth: 96));
        _peerSize.Text = "100";
        ShowPeerSize();
        _peerSize.Committed += () =>
        {
            if (_sizeFor == "") return;
            var fp = _sizeFor;
            var size = int.TryParse(_peerSize.Text.Trim(), out var n) ? LayoutEditor.ClampSize(n) : LayoutEditor.SizeOf(fp);
            _peerSize.Text = size.ToString();
            if (size == LayoutEditor.SizeOf(fp)) return;
            Settings.Current.PeerSize[fp] = size;
            try { Settings.Current.Save(); } catch { }
            _layout.Resized();
        };
        _scroll.Add(new Card("Double-tap Right Ctrl to switch", "Sends the mouse and keyboard to the other PC, or brings them back", right: _shortcut, rightWidth: 84));
        _scroll.Add(new Card("Edge resistance (pixels)", "How far to push past the edge before the pointer crosses. 0 crosses at once.", right: _resistance, rightWidth: 96));
        _scroll.Add(new Card("Keep corners in place", "The pointer does not cross at the corners, so Start and close buttons keep working", right: _corners, rightWidth: 84));
        _scroll.Add(new Card("Notch at the top", "A gap in the middle of the top edge where the pointer stays", right: _notch, rightWidth: 84));
        _scroll.Add(new Card("Glow at the edge", "A soft light where the pointer will cross", right: _glow, rightWidth: 84));
        _scroll.Add(new Card("Arrival effect", "A ripple where the pointer arrives", right: _arrival, rightWidth: 84));
        _scroll.Add(new Card("Hide the idle pointer", "On the PC you are not using", right: _hideIdle, rightWidth: 84));
        _scroll.Add(new Card("Pointer speed (percent)", "Of the other PC's pointer while you control it", right: _pointer, rightWidth: 96));
        _scroll.Add(new Card("Scroll speed (percent)", "Of the other PC's wheel while you control it", right: _scrollSpeed, rightWidth: 96));
        _scroll.Add(new Card("Reverse scrolling", "Scroll the other way on the other PC", right: _reverse, rightWidth: 84));
        _scroll.Add(new Card("Control administrator windows",
            "Lets a paired PC click and type in admin windows here, and stops them taking the mouse when you cross over. Windows asks for permission once.",
            right: _admin, rightWidth: 84));

        _scroll.Add(new SectionHeader("General"));
        _scroll.Add(new Card("Sound", "Play a sound when someone sends you something", right: _sound, rightWidth: 84));
        _scroll.Add(new Card("Start with Windows", "Keep the drop zone ready after you sign in", right: _autostart, rightWidth: 84));
        _scroll.Add(new Card("Updates", "Install new versions automatically", right: _update, rightWidth: 84));
        Card versionCard = null!;
        _scroll.Add(versionCard = new Card($"LocalSend Drop {Updater.CurrentText}", "Check whether a newer version is available",
            right: _checkUpdates, rightWidth: 160));
        _checkUpdates.Click += async (_, _) =>
        {
            _checkUpdates.Enabled = false;
            await checkUpdates(text =>
            {
                // Settings may have been closed while it was checking.
                if (IsHandleCreated && !IsDisposed) BeginInvoke(() => versionCard.Description = text);
            });
            if (!IsDisposed) _checkUpdates.Enabled = true;
        };
        if (Packaging.Supported && !Packaging.IsPackaged)
            _scroll.Add(new Card("Install LocalSend Drop", "Adds it to the Start menu and the right-click menu", right: _install, rightWidth: 112));

        Controls.AddRange([_scroll, _save, _cancel]);
        Ui.OnChange(this, () => { BackColor = Ui.Base; Ui.Chrome(Handle); Invalidate(true); });
        WireCrossing();
    }

    /// <summary>Shows the crossing options, then sends every change to the other PC (and keeps showing theirs).</summary>
    void WireCrossing()
    {
        Reflect();
        void Toggle(ToggleSwitch t, Func<CrossingSettings, Stamper, bool, CrossingSettings> set) =>
            t.Changed += () => { if (!_reflecting) KvmSync.Set((c, at) => set(c, at, t.Checked)); };
        Toggle(_shortcut, (c, at, v) => c with { Shortcut = at.Of(v ? "RightCtrl" : "") });
        Toggle(_corners, (c, at, v) => c with { Corners = at.Of(v) });
        Toggle(_notch, (c, at, v) => c with { Notch = at.Of(v) });
        Toggle(_glow, (c, at, v) => c with { Glow = at.Of(v) });
        Toggle(_arrival, (c, at, v) => c with { Arrival = at.Of(v) });
        Toggle(_hideIdle, (c, at, v) => c with { HideIdle = at.Of(v) });
        Toggle(_reverse, (c, at, v) => c with { ReverseScroll = at.Of(v) });
        void Number(TextField f, int min, int max, Func<CrossingSettings, Stamper, int, CrossingSettings> set) =>
            f.Committed += () =>
            {
                if (_reflecting) return;
                if (int.TryParse(f.Text.Trim(), out var n)) KvmSync.Set((c, at) => set(c, at, Math.Clamp(n, min, max)));
                Reflect();   // shows the value as kept (clamped, or the old one if it was not a number)
            };
        Number(_resistance, 0, 1000, (c, at, v) => c with { ResistancePx = at.Of(v) });
        Number(_pointer, 20, 400, (c, at, v) => c with { PointerSpeed = at.Of(v / 100.0) });
        Number(_scrollSpeed, 20, 400, (c, at, v) => c with { ScrollSpeed = at.Of(v / 100.0) });
        KvmSync.SettingsChanged += OnTheirChange;
    }

    /// <summary>Shows the PCs as they are now (pairing, link and discovery change while Settings is open).</summary>
    void RefreshPcs()
    {
        if (_pcAccess == null || IsDisposed) return;
        ShowPeerSize();
        var rows = PcList.Rows(_pcAccess.Nearby(), Pairing.All, _pcAccess.Linked,
            fp => Settings.Current.Zones.Any(z => string.Equals(z.Peer, fp, StringComparison.OrdinalIgnoreCase)));
        if (rows.SequenceEqual(_pcs.Current)) return;   // nothing new: leave the layout editor alone
        if (_pcs.Show(rows) && IsHandleCreated) _scroll.LayoutCards();
        if (IsHandleCreated) _layout.Reload();
    }

    /// <summary>Shows the size of the PC the editor shows (it can change once that PC's monitors arrive).</summary>
    void ShowPeerSize()
    {
        var fp = LayoutEditor.Peer()?.Fingerprint ?? "";
        if (fp == _sizeFor || _peerSize.ContainsFocus) return;
        _sizeFor = fp;
        _peerSize.Text = (fp == "" ? 100 : LayoutEditor.SizeOf(fp)).ToString();
    }

    void OnTheirChange()
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(Reflect); } catch { }
    }

    void Reflect()
    {
        var c = KvmSync.Load();
        _reflecting = true;
        try
        {
            _shortcut.Checked = c.Shortcut.Value is { Length: > 0 };
            _corners.Checked = c.Corners.Value;
            _notch.Checked = c.Notch.Value;
            _glow.Checked = c.Glow.Value;
            _arrival.Checked = c.Arrival.Value;
            _hideIdle.Checked = c.HideIdle.Value;
            _reverse.Checked = c.ReverseScroll.Value;
            _resistance.Text = c.ResistancePx.Value.ToString();
            _pointer.Text = ((int)Math.Round(c.PointerSpeed.Value * 100)).ToString();
            _scrollSpeed.Text = ((int)Math.Round(c.ScrollSpeed.Value * 100)).ToString();
        }
        finally { _reflecting = false; }
    }

    const int W = 680, MinW = 560, MaxH = 820, MinH = 380, HeaderH = 84, FooterH = 80;

    /// <summary>A dialog-sized window, like Windows' own, as far as the screen has room; the rest scrolls.</summary>
    protected override Size Wanted(Size room)
    {
        var w = Math.Max(S(MinW), Math.Min(S(W), room.Width));
        _scroll.Width = w - 2 * S(32) + S(8);
        var h = S(HeaderH) + _scroll.LayoutCards() + S(FooterH);
        return new(w, Math.Max(S(MinH), Math.Min(Math.Min(h, S(MaxH)), room.Height)));
    }

    protected override void LayOut()
    {
        int w = ClientSize.Width, h = ClientSize.Height, pad = S(32);
        _scroll.SetBounds(pad - S(4), S(HeaderH), w - 2 * pad + S(8), h - S(HeaderH) - S(FooterH));
        _scroll.LayoutCards();
        _save.SetBounds(w - pad - S(120), h - S(FooterH) + S(24), S(120), S(32));
        _cancel.SetBounds(w - pad - S(248), h - S(FooterH) + S(24), S(120), S(32));
        _close = new Rectangle(w - S(52), S(16), S(36), S(36));
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Effects.Show(this, S(10));
    }

    void TrySave()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) { _name.Error = true; _name.Focus(); return; }
        try { Directory.CreateDirectory(_folder); }
        catch { _folderCard.Description = "That folder can't be used. Choose another."; _folderCard.Error = true; return; }
        DialogResult = DialogResult.OK;
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // CS_DROPSHADOW
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Ui.Chrome(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Base);
        int pad = S(32), w = ClientSize.Width, h = ClientSize.Height;
        Ui.DrawText(g, "Settings", Ui.Title(Dpi), new Rectangle(pad, S(24), S(300), S(40)), Ui.Text);
        if (_closeHot) Ui.FillRound(g, Ui.SubtleHover, _close, S(4));
        Ui.DrawIcon(g, Dpi, Ui.GlyphClose, 10f, _close, Ui.Text);

        var fy = h - S(FooterH);
        using (var line = new Pen(Ui.Divider)) g.DrawLine(line, 0, fy, w, fy);
    }

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_close.Contains(e.Location)) { DialogResult = DialogResult.Cancel; return; }
        if (e.Button == MouseButtons.Left && e.Y < S(HeaderH))
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 2, 0); // drag the window by its header
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hot = _close.Contains(e.Location);
        if (hot != _closeHot) { _closeHot = hot; Invalidate(_close); }
    }

    public string DeviceName => _name.Text.Trim();
    public string SaveDir => _folder.Trim();
    public string ReceiveMode => Modes[_modes.FindIndex(r => r.Selected)].Key;
    public string Corner => _corner.Corner;
    public string? Monitor => _corner.Monitor;
    public bool Sound => _sound.Checked;
    public bool Autostart => _autostart.Checked;
    public bool AutoUpdate => _update.Checked;
    public bool DoNotDisturb => _quiet.Checked;
    public bool AdminHelper => _admin.Checked;
    public bool ForgetTrusted { get; private set; }
    public int OpenDelay => Delays[Math.Max(0, _delays.FindIndex(r => r.Selected))].Ms;
    public string ZoneStyle => Zones[Math.Max(0, _zones.FindIndex(r => r.Selected))].Key;
    public string Theme => Looks[Math.Max(0, _looks.FindIndex(r => r.Selected))].Look.ToString();

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        KvmSync.SettingsChanged -= OnTheirChange;
        _pcTimer.Dispose();
        if (DialogResult != DialogResult.OK && Ui.Style != _originalLook) Ui.SetStyle(_originalLook);
        base.OnFormClosed(e);
    }
}

/// <summary>Vertical stack of section headers and cards that scrolls.</summary>
sealed class ScrollPanel : Panel, IMessageFilter
{
    readonly List<Control> _items = [];
    readonly ScrollThumb _thumb;
    readonly System.Windows.Forms.Timer _hover = new() { Interval = 120 };
    int _offset, _content, _dpi;

    public ScrollPanel()
    {
        DoubleBuffered = true;
        BackColor = Ui.Base;
        Ui.OnChange(this, () => BackColor = Ui.Base);
        _thumb = new ScrollThumb(this) { Visible = false };
        Controls.Add(_thumb);
        // Like Windows 11: the scrollbar only shows while the mouse is over the list.
        _hover.Tick += (_, _) =>
        {
            var show = _content > ClientSize.Height && IsHandleCreated && ClientRectangle.Contains(PointToClient(Cursor.Position));
            if (show || !_thumb.Dragging) _thumb.Visible = show || _thumb.Dragging;
        };
        HandleCreated += (_, _) => { Application.AddMessageFilter(this); _hover.Start(); };
        HandleDestroyed += (_, _) => { Application.RemoveMessageFilter(this); _hover.Stop(); };
    }

    public void Add(Control c)
    {
        _items.Add(c);
        Controls.Add(c);
        _thumb.BringToFront();
        c.Enter += (_, _) => ScrollIntoView(c);   // tabbing to a card off screen brings it into view
    }

    public int Offset => _offset;
    public int Content => _content;

    /// <summary>Stacks the items (4 px between cards, like Windows Settings); returns the content height.</summary>
    public int LayoutCards()
    {
        var dpi = Ui.DpiOf(this);
        int S(int v) => WindowFit.Scale(v, dpi);
        if (_dpi > 0 && _dpi != dpi) _offset = (int)((long)_offset * dpi / _dpi);   // the same card stays at the top
        _dpi = dpi;
        var w = ClientSize.Width - S(8) - S(8);   // room on the right for the thin scrollbar
        var y = 0;
        foreach (var c in _items)
        {
            var h = c is Card card ? card.Measure(w) : S(40);
            if (c is SectionHeader && y > 0) y += S(16);
            c.SetBounds(S(4), y - _offset, w, h);
            c.Tag = y;
            y += h + (c is Card ? S(4) : 0);
        }
        _content = y + S(8);
        ScrollTo(_offset);   // no further than the end, if there is less to scroll now
        _thumb.Place();
        return _content;
    }

    public void ScrollTo(int offset)
    {
        var max = Math.Max(0, _content - ClientSize.Height);
        offset = Math.Clamp(offset, 0, max);
        if (offset == _offset) return;
        var delta = _offset - offset;
        _offset = offset;
        SuspendLayout();
        foreach (var c in _items) c.Top += delta;
        ResumeLayout(false);
        _thumb.Place();
        Update();
    }

    void ScrollIntoView(Control c)
    {
        if (c.Top < 0) ScrollTo(_offset + c.Top);
        else if (c.Bottom > ClientSize.Height) ScrollTo(_offset + c.Bottom - ClientSize.Height);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); ScrollTo(_offset); _thumb.Place(); }

    // The wheel goes to whatever card is under the mouse; scroll the list instead.
    public bool PreFilterMessage(ref Message m)
    {
        const int WM_MOUSEWHEEL = 0x020A;
        if (m.Msg != WM_MOUSEWHEEL || !Visible || !IsHandleCreated) return false;
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) return false;
        var delta = (short)((long)m.WParam >> 16);
        ScrollTo(_offset - delta * WindowFit.Scale(48, Ui.DpiOf(this)) / 120);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hover.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The thin overlay scrollbar: a line that thickens under the mouse and can be dragged.</summary>
sealed class ScrollThumb : Drawn
{
    readonly ScrollPanel _owner;
    int _grabY, _grabOffset;
    public bool Dragging { get; private set; }

    public ScrollThumb(ScrollPanel owner) { _owner = owner; Cursor = Cursors.Default; }

    public void Place()
    {
        var h = _owner.ClientSize.Height;
        if (_owner.Content <= h) { Visible = false; return; }
        SetBounds(_owner.ClientSize.Width - S(12), 0, S(12), h);
        Invalidate();
    }

    Rectangle Thumb()
    {
        var h = Height;
        var len = Math.Max(S(32), (int)((long)h * h / Math.Max(1, _owner.Content)));
        var travel = h - len;
        var max = Math.Max(1, _owner.Content - h);
        return new Rectangle(0, (int)((long)travel * _owner.Offset / max), Width, len);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Base);
        var t = Thumb();
        var wide = Hot || Dragging;
        var w = wide ? S(6) : S(2);
        var r = new Rectangle(Width - S(3) - w, t.Top + S(2), w, t.Height - S(4));
        Ui.FillRound(g, wide ? Ui.TextSecondary : Ui.TextTertiary, r, w / 2f);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var t = Thumb();
        if (!t.Contains(e.Location))
        {
            // Click on the track: jump a page that way.
            _owner.ScrollTo(_owner.Offset + (e.Y < t.Top ? -1 : 1) * _owner.ClientSize.Height * 9 / 10);
            return;
        }
        Dragging = true;
        _grabY = e.Y;
        _grabOffset = _owner.Offset;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Dragging) return;
        var t = Thumb();
        var travel = Math.Max(1, Height - t.Height);
        _owner.ScrollTo(_grabOffset + (int)((long)(e.Y - _grabY) * (_owner.Content - Height) / travel));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Dragging = false;
        Capture = false;
        Invalidate();
    }
}

sealed class SectionHeader : Drawn
{
    public SectionHeader(string text) => Text = text;

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Ui.Base);
        Ui.DrawText(e.Graphics, Text, Ui.BodyStrong(Dpi), new Rectangle(S(2), S(12), Width, S(24)), Ui.Text);
    }
}

/// <summary>A Windows Settings card: title and description, a control on the right and/or content below.</summary>
sealed class Card : Drawn
{
    readonly string _title;
    string? _description;
    bool _error;
    readonly Control? _right;
    readonly int _rightWidth;
    readonly Control[] _below;

    public Card(string title, string? description, Control? right = null, int rightWidth = 0, Control[]? below = null)
    {
        _title = title;
        _description = description;
        _right = right;
        _rightWidth = rightWidth;
        _below = below ?? [];
        if (right != null) Controls.Add(right);
        foreach (var c in _below) Controls.Add(c);
    }

    public string? Description
    {
        get => _description;
        set
        {
            _description = value;
            _error = false;
            if (IsHandleCreated && Parent is ScrollPanel list) list.LayoutCards();   // it may need another line
            Invalidate();
        }
    }
    public bool Error { get => _error; set { _error = value; Invalidate(); } }
    public override Color BackFill => Ui.Card;

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    int _descriptionH;   // it wraps, so nothing of it is cut off; a folder stays on one line, shortened in the middle

    int HeaderHeight => _description == null ? S(48) : S(50) + Math.Max(S(18), _descriptionH);
    int TextWidth(int width) => width - S(32) - (_right != null ? S(_rightWidth) + S(16) : 0);

    /// <summary>Lays out children for the given width and returns the card's height.</summary>
    public int Measure(int width)
    {
        _descriptionH = _description == null || Path.IsPathRooted(_description) ? 0
            : TextRenderer.MeasureText(_description, Ui.Caption(Dpi), new Size(TextWidth(width), int.MaxValue), Wrap).Height;
        var y = HeaderHeight;
        if (_right != null)
            _right.SetBounds(width - S(16) - S(_rightWidth), (HeaderHeight - S(32)) / 2, S(_rightWidth), S(32));
        foreach (var c in _below)
        {
            var h = c is CornerPicker ? S(150) : c is LayoutEditor ? S(220) : c is PcList pcs ? S(52) * pcs.Lines : S(52);
            c.SetBounds(S(16), y, width - S(32), h);
            y += h;
        }
        return y + (_below.Length > 0 ? S(12) : 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Ui.Base);
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        Ui.FillRound(g, Ui.Card, r, S(4));
        Ui.StrokeRound(g, Ui.CardStroke, r, S(4));
        var textW = TextWidth(Width);
        if (_description == null)
            Ui.DrawText(g, _title, Ui.Body(Dpi), new Rectangle(S(16), 0, textW, HeaderHeight), Ui.Text);
        else
        {
            Ui.DrawText(g, _title, Ui.Body(Dpi), new Rectangle(S(16), S(14), textW, S(20)), Ui.Text);
            var color = _error ? Ui.Error : Ui.TextSecondary;
            if (_descriptionH > S(18))
                Ui.DrawWrapped(g, _description, Ui.Caption(Dpi), new Rectangle(S(16), S(36), textW, _descriptionH), color, Wrap);
            else
                Ui.DrawText(g, _description, Ui.Caption(Dpi), new Rectangle(S(16), S(35), textW, S(18)), color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.PathEllipsis);
        }
    }
}

/// <summary>Windows 11 text box: control fill, hairline border, accent underline when focused.</summary>
sealed class TextField : Drawn
{
    readonly TextBox _box = new() { BorderStyle = BorderStyle.None };
    bool _error;

    public TextField()
    {
        SetFont();
        _box.HandleCreated += (_, _) => SetFont();   // Windows Forms scales a font itself when the box comes to life on another scale
        _box.GotFocus += (_, _) => Invalidate();
        _box.LostFocus += (_, _) => { Invalidate(); Committed?.Invoke(); };
        _box.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Committed?.Invoke();
        };
        _box.TextChanged += (_, _) => { if (_error) Error = false; };
        Controls.Add(_box);
        Cursor = Cursors.IBeam;
        Recolor();
        Ui.OnChange(this, () => { Recolor(); ScaleChanged(); });
    }

    void SetFont() => _box.Font = Ui.Body(Dpi);
    public override void ScaleChanged() { SetFont(); PerformLayout(); base.ScaleChanged(); }

    void Recolor()
    {
        var bg = Ui.Solid(_box.Focused ? (Ui.Dark ? Ui.Flyout : Color.White) : Ui.ControlFill);
        if (_box.BackColor != bg) _box.BackColor = bg;
        if (_box.ForeColor != Ui.Text) _box.ForeColor = Ui.Text;
    }

    /// <summary>Raised when typing is finished: Enter, or leaving the box.</summary>
    public event Action? Committed;

    public override string Text { get => _box.Text; set => _box.Text = value; }
    public int MaxLength { get => _box.MaxLength; set => _box.MaxLength = value; }
    public bool Error { get => _error; set { _error = value; Invalidate(); } }
    public new void Focus() => _box.Focus();

    protected override void OnClick(EventArgs e) { base.OnClick(e); _box.Focus(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        _box.SetBounds(S(11), (Height - _box.PreferredHeight) / 2, Width - S(22), _box.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Recolor();
        var g = e.Graphics;
        PaintBack(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        var radius = 4 * Scale_;
        Ui.FillRound(g, _box.BackColor, r, radius);
        Ui.StrokeRound(g, _error ? Ui.Error : Ui.ControlStroke, r, radius);
        // Bottom edge: hairline at rest, 2 px accent while typing.
        var focused = _box.Focused;
        var h = focused || _error ? 2 * Scale_ : Scale_;
        using var b = new SolidBrush(_error ? Ui.Error : focused ? Ui.Accent : Ui.StrongStroke);
        using var clip = Ui.Round(r, radius);
        g.SetClip(clip);
        g.FillRectangle(b, 0, Height - h, Width, h);
        g.ResetClip();
    }
}

/// <summary>Windows 11 radio button with a title and a description.</summary>
sealed class RadioRow : Drawn
{
    readonly string _title, _sub;
    bool _selected;

    public RadioRow(string title, string sub) { _title = title; _sub = sub; TabStop = true; }

    public bool Selected { get => _selected; set { _selected = value; Invalidate(); } }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) OnClick(EventArgs.Empty);
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        PaintBack(g);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var size = S(20);
        var dot = new Rectangle(0, S(6), size, size);
        if (_selected)
        {
            using (var b = new SolidBrush(Hot ? Ui.AccentHover : Ui.Accent)) g.FillEllipse(b, dot);
            var inner = Rectangle.Inflate(dot, -S(Hot ? 4 : 5), -S(Hot ? 4 : 5));
            using var ib = new SolidBrush(Ui.TextOnAccent);
            g.FillEllipse(ib, inner);
        }
        else
        {
            using (var b = new SolidBrush(Hot ? Ui.ControlHover : Ui.ControlFill)) g.FillEllipse(b, dot);
            using var pen = new Pen(Ui.StrongStroke, Scale_);
            g.DrawEllipse(pen, dot);
        }
        var x = dot.Right + S(12);
        Ui.DrawText(g, _title, Ui.Body(Dpi), new Rectangle(x, S(4), Width - x, S(22)), Ui.Text);
        Ui.DrawText(g, _sub, Ui.Caption(Dpi), new Rectangle(x, S(25), Width - x, S(18)), Ui.TextSecondary);
        FocusRect(g, new Rectangle(0, 0, Width, Height - S(4)), 4 * Scale_);
    }
}

/// <summary>Windows 11 toggle switch with its On/Off label.</summary>
sealed class ToggleSwitch : Drawn
{
    bool _checked;

    public ToggleSwitch() => TabStop = true;

    public bool Checked { get => _checked; set { var was = _checked; _checked = value; Invalidate(); if (was != value) Changed?.Invoke(); } }

    /// <summary>Raised when the switch is flipped (by mouse, keyboard or code).</summary>
    public event Action? Changed;

    protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space) Checked = !Checked;
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        PaintBack(g);
        var track = new RectangleF(Width - S(40) - 0.5f, (Height - S(20)) / 2f, S(40), S(20));
        Ui.DrawText(g, _checked ? "On" : "Off", Ui.Body(Dpi), new Rectangle(0, 0, (int)track.Left - S(12), Height), Ui.Text,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        var knob = S(Hot ? 14 : 12);
        if (_checked)
        {
            Ui.FillRound(g, Hot ? Ui.AccentHover : Ui.Accent, track, track.Height / 2);
            using var b = new SolidBrush(Ui.TextOnAccent);
            g.FillEllipse(b, track.Right - S(4) - knob, track.Top + (track.Height - knob) / 2, knob, knob);
        }
        else
        {
            Ui.FillRound(g, Hot ? Ui.ControlHover : Ui.ControlFill, track, track.Height / 2);
            Ui.StrokeRound(g, Ui.StrongStroke, track, track.Height / 2, Scale_);
            using var b = new SolidBrush(Ui.TextSecondary);
            g.FillEllipse(b, track.Left + S(4), track.Top + (track.Height - knob) / 2, knob, knob);
        }
        FocusRect(g, Rectangle.Round(RectangleF.Inflate(track, S(3), S(3))), track.Height / 2 + S(3));
    }
}

/// <summary>
/// Your monitors, arranged as Windows arranges them (as in Display settings).
/// Select a corner of any monitor to put the drop zone there.
/// </summary>
sealed class CornerPicker : Drawn
{
    static readonly (string Key, string Name)[] Corners =
        [("TopLeft", "top left"), ("TopRight", "top right"), ("BottomLeft", "bottom left"), ("BottomRight", "bottom right"),
         ("TopCenter", "top centre")];

    string _corner = "TopLeft";
    string? _monitor;
    (string Monitor, string Corner)? _hover;
    readonly List<(Screen Screen, Rectangle Box, string Name)> _boxes = [];

    public string Corner { get => _corner; set { _corner = value; Invalidate(); } }
    /// <summary>Screen.DeviceName, or null for the main monitor.</summary>
    public string? Monitor { get => _monitor; set { _monitor = value; Invalidate(); } }

    public CornerPicker() => Cursor = Cursors.Hand;

    /// <summary>The monitor the drop zone is on now: the main one while the chosen one is unplugged.</summary>
    string Selected => Screen.AllScreens.Any(s => s.DeviceName == _monitor) ? _monitor! : Screen.PrimaryScreen!.DeviceName;

    void LayoutBoxes()
    {
        _boxes.Clear();
        var screens = Screen.AllScreens;
        var all = screens.Select(s => s.Bounds).Aggregate(Rectangle.Union);
        var area = new Rectangle(0, S(4), Math.Min(Width, S(320)), S(104));
        var scale = Math.Min((double)area.Width / all.Width, (double)area.Height / all.Height);
        var gap = S(4);
        for (var i = 0; i < screens.Length; i++)
        {
            var b = screens[i].Bounds;
            var box = new Rectangle(area.Left + (int)((b.Left - all.Left) * scale) + gap, area.Top + (int)((b.Top - all.Top) * scale) + gap,
                (int)(b.Width * scale) - 2 * gap, (int)(b.Height * scale) - 2 * gap);
            _boxes.Add((screens[i], box, $"Monitor {i + 1}"));
        }
    }

    (string, string)? HitTest(Point p)
    {
        foreach (var (screen, box, _) in _boxes)
        {
            if (!box.Contains(p)) continue;
            // The middle third of the top half is the top centre.
            if (p.Y < box.Top + box.Height / 2 && Math.Abs(p.X - (box.Left + box.Width / 2)) < box.Width / 6)
                return (screen.DeviceName, "TopCenter");
            var right = p.X > box.Left + box.Width / 2;
            var bottom = p.Y > box.Top + box.Height / 2;
            return (screen.DeviceName, (bottom ? "Bottom" : "Top") + (right ? "Right" : "Left"));
        }
        return null;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayoutBoxes(); }
    public override void ScaleChanged() { LayoutBoxes(); base.ScaleChanged(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var h = HitTest(e.Location);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = null; base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (HitTest(e.Location) is not { } h) return;
        _monitor = h.Item1 == Screen.PrimaryScreen!.DeviceName ? null : h.Item1;
        _corner = h.Item2;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        PaintBack(g);
        if (_boxes.Count == 0) LayoutBoxes();

        foreach (var (screen, box, _) in _boxes)
        {
            var chosen = screen.DeviceName == Selected;
            Ui.FillRound(g, Ui.ControlFill, box, S(4));
            Ui.StrokeRound(g, chosen ? Ui.Accent : Ui.StrongStroke, box, S(4), chosen ? 2 * Scale_ : Scale_);
            if (_boxes.Count > 1)
                Ui.DrawText(g, (_boxes.FindIndex(b => b.Screen == screen) + 1).ToString(), Ui.Subtitle(Dpi), box,
                    Ui.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (chosen) DrawL(g, box, _corner, Ui.Accent);
            if (_hover is { } h && h.Item1 == screen.DeviceName && !(chosen && h.Item2 == _corner))
                DrawL(g, box, h.Item2, Ui.TextTertiary);
        }

        var showing = _hover ?? (Selected, _corner);
        var monitorName = _boxes.FirstOrDefault(b => b.Screen.DeviceName == showing.Item1).Name ?? "Monitor";
        var cornerName = Corners.First(c => c.Key == showing.Item2).Name;
        var label = _boxes.Count > 1 ? $"{monitorName}, {cornerName}" : char.ToUpper(cornerName[0]) + cornerName[1..];
        Ui.DrawText(g, label, Ui.Body(Dpi), new Rectangle(0, S(120), Width, S(22)),
            _hover != null && _hover != (Selected, _corner) ? Ui.TextSecondary : Ui.Text);
    }

    void DrawL(Graphics g, Rectangle s, string key, Color c)
    {
        int len = Math.Min(S(24), Math.Min(s.Width, s.Height) / 3), t = S(3), inset = S(6);
        if (key == "TopCenter")
        {
            Ui.FillRound(g, c, new Rectangle(s.Left + (s.Width - len) / 2, s.Top + inset, len, t), t / 2f);
            return;
        }
        var right = key.EndsWith("Right");
        var bottom = key.StartsWith("Bottom");
        var x = right ? s.Right - inset - len : s.Left + inset;
        var y = bottom ? s.Bottom - inset - len : s.Top + inset;
        Ui.FillRound(g, c, new Rectangle(x, bottom ? y + len - t : y, len, t), t / 2f);
        Ui.FillRound(g, c, new Rectangle(right ? x + len - t : x, y, t, len), t / 2f);
    }
}
