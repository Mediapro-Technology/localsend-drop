using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

namespace LocalSendDrop;

static class Program
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "LocalSendDrop";

    /// <summary>
    /// Runs on the UI thread and hands back the result without making the caller's thread wait there
    /// (Control.Invoke from a server thread piled every request up behind a busy window).
    /// </summary>
    static Task<T> OnUi<T>(Control c, Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            c.BeginInvoke(() =>
            {
                try { tcs.SetResult(f()); }
                catch (Exception e) { tcs.SetException(e); }
            });
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException) { tcs.SetException(e); }   // window gone
        return tcs.Task;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--list")) return ListDevices();
        if (args.Length == 2 && args[0] == "--snapshot") return Snapshot.Run(args[1]);
        if (args.Length >= 2 && args[0] == "--qr-serve") return Snapshot.QrServe(args[1..]);
        if (args.Length == 1 && args[0] == "--qr-inbox") return Snapshot.QrInbox();
        if (args.Length == 2 && args[0] == "--screen-test") return Snapshot.ScreenTest(args[1]);
        if (args.Length == 3 && args[0] == "--send") return SendCli(args[1], args[2]);
        if (args.Length >= 1 && args[0] == "--kvm-hooktest") return InputTest.HookTest(args.Length > 1 && int.TryParse(args[1], out var s) ? s : 10);
        if (args.Length == 1 && args[0] == "--kvm-injecttest") return InputTest.InjectTest();
        if (args.Length == 1 && args[0] == "--kvm-loopback") return KvmTest.Loopback();
        if (args.Length == 1 && args[0] == "--input-helper") return AdminHelper.RunHelper();
        if (args.Length == 1 && args[0] == "--kvm-helpertest") return HelperTest.Run();
        if (args.Length == 1 && args[0] == "--kvm-dragtest") return DragTest.Run();

        // Explorer's "Send with LocalSend Drop" passes: --share "<path>"
        var share = args.Length >= 2 && args[0] == "--share" ? args.Skip(1).ToList() : null;
        // Started from Windows' Share sheet?
        string? shareText = null;
        if (share == null && ShareTarget.Read() is { } shared)
        {
            if (shared.Paths.Count > 0) share = shared.Paths;
            else shareText = shared.Text;
        }
        var updated = args.Contains("--updated");
        // Taskbar list: --send-to <fingerprint>
        var sendTo = args.Length == 2 && args[0] == "--send-to" ? args[1] : null;
        if (sendTo != null && Mutex.TryOpenExisting(@"Local\LocalSendDrop", out var runningCopy))
        {
            runningCopy.Dispose();
            if (Shell.SendToDeviceRunning(sendTo)) return 0;
        }
        if ((share != null || shareText != null) && Mutex.TryOpenExisting(@"Local\LocalSendDrop", out var running))
        {
            running.Dispose();
            if (shareText != null ? Shell.SendTextToRunning(shareText) : Shell.SendToRunning(share!)) return 0;
        }

        // Windows blocks drag-and-drop from Explorer into elevated windows, so an
        // admin-launched copy restarts itself as the normal user.
        // Development builds (run from bin\) and test identities (LSDROP_DATA) must never touch the
        // real install: no relaunch through Explorer, Start-with-Windows or right-click changes.
        var devBuild = Environment.ProcessPath!.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
                       Environment.GetEnvironmentVariable("LSDROP_DATA") is { Length: > 0 };
        if (!devBuild && !Packaging.IsPackaged && IsElevated() && RelaunchUnelevated()) return 0;

        // A test identity (LSDROP_DATA) gets its own lock so it can run beside the real app.
        var lockName = Environment.GetEnvironmentVariable("LSDROP_DATA") is { Length: > 0 } testData
            ? @"Local\LocalSendDrop." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(testData)))[..12]
            : @"Local\LocalSendDrop";
        using var single = new Mutex(true, lockName, out var first);
        if (!first && updated)
        {
            // Just updated: the previous version is still shutting down.
            try { first = single.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { first = true; }
        }
        using var openSettings = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LocalSendDrop.settings");
        if (!first)
        {
            if (shareText != null) Shell.SendTextToRunning(shareText);
            else if (share != null) Shell.SendToRunning(share);
            else openSettings.Set(); // launching it again while it runs opens Settings
            return 0;
        }
        Updater.CleanUp();

        ApplicationConfiguration.Initialize();
        Diag.Install();

        var settings = Settings.Current;
        if (devBuild) { }
        else if (!settings.FirstRunDone)
        {
            // It's meant to always be there, so start with Windows by default.
            SetAutostart(true);
            settings.FirstRunDone = true;
            settings.Save();
        }
        else if (IsAutostart()) SetAutostart(true); // points it at this copy (the package after migrating)

        var id = Identity.LoadOrCreate();
        Discovery discovery;
        Server server;
        try { (discovery, server) = StartNetwork(id); }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "LocalSend Drop", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        using var tray = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application,
            Text = "LocalSend Drop — drag files to the top-left corner",
            Visible = true,
        };
        List<string>? publicWarning = null;   // the Public networks the latest balloon named; null if it's another notice
        void Notify(string text, bool error)
        {
            publicWarning = null;
            tray.ShowBalloonTip(3000, "LocalSend Drop", text, error ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        using var panel = new DropPanel(id, discovery, Notify);
        using var card = new IncomingCard { CancelReceive = server.CancelCurrent };
        _ = card.Handle; // so background threads can BeginInvoke before it's first shown
        Diag.WatchHangs(card);

        server.AskAccept = async (r, ct) =>
        {
            var s = Settings.Current;
            // Files for a drag you're doing yourself, from a paired PC: no question, no card.
            if (r.KvmDrop != null) return true;
            // We asked them for this file: take it without asking again.
            if (FileRequests.Consume(r.SenderFingerprint))
            {
                card.BeginInvoke(() => card.Receiving(r));
                return true;
            }
            if (Quiet.Active)
            {
                // Declined quietly; Recent shows who tried.
                History.Add(new HistoryEntry
                {
                    Time = DateTime.UtcNow, Received = true, Peer = r.SenderAlias, PeerFingerprint = r.SenderFingerprint,
                    Title = History.TitleFor(r.Files.Select(f => f.FileName).ToList()),
                    Ok = false, Error = "declined during Do not disturb",
                });
                return false;
            }
            // Their little mouth hops over to hand it in; or ours brings it.
            var food = Thumbs.FromDataUri(r.Files.FirstOrDefault(f => f.Thumbnail != null)?.Thumbnail);
            if (r.SenderCreature is { } colour)
            {
                var who = panel.Find(r.SenderFingerprint) is { } sender ? DropPanel.DisplayName(sender) : r.SenderAlias;
                await OnUi(panel, () => { if (!ct.IsCancellationRequested) Visitor.Play(colour, who, food); return true; }).WaitAsync(ct);
                await Task.Delay(1500, ct);
            }
            else if (await OnUi(panel, () => !ct.IsCancellationRequested && panel.Arrive(food)).WaitAsync(ct)) await Task.Delay(900, ct);
            var trusted = r.SenderFingerprint.Length > 0 && s.Trusted.Contains(r.SenderFingerprint);
            if (s.ReceiveMode == "all" || (s.ReceiveMode == "known" && trusted))
            {
                card.BeginInvoke(() => card.Receiving(r));
                return true;
            }
            var ok = await await OnUi(card, () => ct.IsCancellationRequested ? Task.FromResult(false) : card.Ask(r, ct)).WaitAsync(ct);
            if (ok && !trusted && r.SenderFingerprint.Length > 0)
                card.BeginInvoke(() => { s.Trusted.Add(r.SenderFingerprint); s.Save(); });
            return ok;
        };
        server.Progress += (s, got, total) => card.BeginInvoke(() => card.OnProgress(s, got, total));
        server.Finished += (s, saved) => card.BeginInvoke(() => card.OnFinished(s, saved));
        server.Failed += (s, reason) => card.BeginInvoke(() => card.OnFailed(s, reason));
        server.Reconnecting += s => card.BeginInvoke(() => card.OnReconnecting(s));
        server.MessageReceived += (alias, fingerprint, text) =>
        {
            if (fingerprint.Length > 0) Notes.Add(fingerprint, fromMe: false, text);
            var first = text.Replace("\r", "").Split('\n')[0].Trim();
            History.Add(new HistoryEntry
            {
                Time = DateTime.UtcNow, Received = true, Peer = alias, Ok = true, Text = text,
                Title = first.Length > 0 ? $"\u201C{first}\u201D" : "Message",
            });
            if (!Quiet.Active) card.BeginInvoke(() => card.OnMessage(alias, fingerprint, text));
        };
        server.Ended += (r, saved, error) => History.Add(new HistoryEntry
        {
            Time = DateTime.UtcNow, Received = true, Peer = r.SenderAlias, PeerFingerprint = r.SenderFingerprint,
            Paths = saved, Title = saved.Count > 0 ? History.TitleFor(saved) : History.TitleFor(r.Files.Select(f => f.FileName).ToList()),
            Ok = error == null, Error = error,
        });

        // The package brings its own right-click entry; a plain .exe uses the classic one.
        if (Packaging.IsPackaged) Shell.Unregister(); else if (!devBuild) Shell.Register();
        Shell.Listen(paths => panel.BeginInvoke(() => panel.ShowShare(paths)),
                     text => panel.BeginInvoke(() => panel.ShowShareText(text)),
                     fingerprint => panel.BeginInvoke(() => panel.PickAndSend(fingerprint)));
        History.Changed += JumpListMenu.Update;
        JumpListMenu.Update();

        // A plain .exe moves itself into the installed package, then hands over.
        async Task<bool> InstallPackage(bool mayPrompt)
        {
            if (Packaging.IsPackaged || !Packaging.Supported) return false;
            // A development build (run from bin\) must not replace the installed copy.
            if (!mayPrompt && Environment.ProcessPath!.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)) return false;
            if (mayPrompt) Notify("Installing LocalSend Drop… approve the Windows prompt", false);
            string? error;
            try { error = await Packaging.MigrateAsync(mayPrompt); }
            catch (Exception ex) { error = ex.Message; }
            if (error != null)
            {
                if (mayPrompt) Notify($"Couldn't install: {error}", true);
                return false;
            }
            Shell.Unregister();
            Packaging.LaunchInstalled("--updated");
            Application.Exit();
            return true;
        }
        _ = Task.Delay(TimeSpan.FromSeconds(8)).ContinueWith(_ => panel.BeginInvoke(async () =>
        {
            try
            {
                var first = !Settings.Current.ShellMenuOffered;
                if (first) { Settings.Current.ShellMenuOffered = true; Settings.Current.Save(); }
                await InstallPackage(mayPrompt: first);
            }
            catch (Exception e) { Diag.Log($"package install: {e}"); }
        }));

        var menu = Ui.Menu();
        var quiet = new ToolStripMenuItem("Do not disturb") { Checked = Settings.Current.DoNotDisturb };
        void ToggleQuiet()
        {
            var st = Settings.Current;
            st.DoNotDisturb = !st.DoNotDisturb;
            st.Save();
            quiet.Checked = st.DoNotDisturb;
            panel.Invalidate();
            Notify(st.DoNotDisturb ? "Do not disturb is on. Incoming files are declined." : "Do not disturb is off", false);
        }
        quiet.Click += (_, _) => ToggleQuiet();
        panel.ToggleQuiet = ToggleQuiet;

        // ---- quick notes ----
        var openNotes = new Dictionary<string, NotesForm>();
        void OpenNotes(string fingerprint, string name)
        {
            if (openNotes.TryGetValue(fingerprint, out var existing)) { existing.Activate(); return; }
            var form = new NotesForm(fingerprint, name, async text =>
            {
                if (panel.Find(fingerprint) is not { } device) return "they're not nearby right now";
                try
                {
                    await Sender.SendAsync(id, discovery.HttpPort, device, [new SendItem("message.txt", null, text)],
                        () => null, new Progress<(string, double?)>(), CancellationToken.None);
                    return null;
                }
                catch (Exception ex) { return ex.Message; }
            });
            openNotes[fingerprint] = form;
            form.FormClosed += (_, _) => { openNotes.Remove(fingerprint); form.Dispose(); };
            form.Show();
        }
        panel.ShareByQr = (items, text) =>
        {
            if (items.Count == 0 && string.IsNullOrEmpty(text)) return;
            var form = new QrForm(QrShare.Start(id.Alias, items, text));
            form.FormClosed += (_, _) => form.Dispose();
            form.Show();
        };
        panel.ReceiveByQr = () =>
        {
            var share = QrShare.Start(id.Alias, [], null, upload: true);
            share.FileReceived += path => History.Add(new HistoryEntry
            {
                Time = DateTime.UtcNow, Received = true, Peer = "a phone", Paths = [path], Title = Path.GetFileName(path), Ok = true,
            });
            var form = new QrForm(share);
            form.FormClosed += (_, _) => form.Dispose();
            form.Show();
        };
        panel.OpenNotes = d => OpenNotes(d.Fingerprint, DropPanel.DisplayName(d));
        card.Reply = (fingerprint, alias) => OpenNotes(fingerprint, panel.Find(fingerprint) is { } d ? DropPanel.DisplayName(d) : alias);

        // ---- asking for a file ----
        panel.AskForFile = async d =>
        {
            var name = DropPanel.DisplayName(d);
            var note = PromptForm.Ask($"Ask {name} for a file", "Optional: say what you need", "Ask", allowEmpty: true);
            if (note == null) return;
            FileRequests.Remember(d.Fingerprint);
            var error = await FileRequests.SendAsync(id, discovery.HttpPort, d, note.Trim());
            Notify(error == null ? $"Asked {name}. Their file will arrive without a prompt." : $"Couldn't ask {name}: {error}", error != null);
        };
        server.FileRequested += req => card.BeginInvoke(() => card.OnFileRequest(req));

        // ---- waving ----
        panel.Wave = async d =>
        {
            var name = DropPanel.DisplayName(d);
            var error = await Waves.SendAsync(id, d);
            Notify(error == null ? $"You waved at {name}" : $"Couldn't wave at {name}: {error}", error != null);
        };
        server.Waved += (alias, fingerprint) => card.BeginInvoke(() =>
        {
            panel.Waved();
            card.OnWave(panel.Find(fingerprint) is { } d ? DropPanel.DisplayName(d) : alias, fingerprint);
        });
        // ---- showing your screen ----
        panel.ShowScreen = async d =>
        {
            var name = DropPanel.DisplayName(d);
            var area = Screen.FromPoint(Cursor.Position).Bounds;
            var token = ScreenShare.Start(d.Fingerprint, name, area);
            var error = await ScreenShare.OfferAsync(id, discovery.HttpPort, d, token);
            if (error != null)
            {
                ScreenShare.Stop();
                Notify($"Couldn't show your screen to {name}: {error}", true);
                return;
            }
            new SharingBar(area).Show();
        };
        server.ScreenOffered += offer => card.BeginInvoke(() =>
            card.OnScreenOffer(panel.Find(offer.Fingerprint) is { } d ? DropPanel.DisplayName(d) : offer.Alias, offer));
        card.WatchScreen = offer => new ScreenViewer(offer, id).Show();

        // ---- one mouse and keyboard for paired PCs ----
        KvmDrag.Init(id, discovery, a => panel.BeginInvoke(a));
        server.Ended += (r, saved, error) => { if (r.KvmDrop is { } token) KvmDrag.Arrived(token, error); };
        Pairing.Ui = a => panel.BeginInvoke(a);
        KvmRemote.Ui = a => panel.BeginInvoke(a);
        Pairing.AskAccept = card.OnPairRequest;
        Kvm? kvm = null;
        void StartKvm()
        {
            try { kvm = new Kvm(id, discovery, a => panel.BeginInvoke(a), Notify); }
            catch (Exception ex) { Notify($"Sharing the mouse and keyboard is off: {ex.Message}", true); }
        }
        // While Beamer runs, sharing is off (it would fight over the mouse); it returns when Beamer quits.
        using var beamer = new BeamerWatch();
        if (beamer.Running) KvmLog.Write("Beamer is running: sharing paused");
        else StartKvm();
        beamer.Changed += running => panel.BeginInvoke(() =>
        {
            if (running)
            {
                KvmLog.Write("Beamer started: sharing paused");
                kvm?.TakeBack();
                kvm?.Dispose();
                kvm = null;
            }
            else if (kvm == null)
            {
                KvmLog.Write("Beamer quit: sharing back on");
                StartKvm();
            }
            panel.Invalidate();
        });
        // Locking or signing out here: control comes home first.
        SystemEvents.SessionSwitch += (_, _) => kvm?.TakeBack();
        panel.PairKvm = async d =>
        {
            var name = DropPanel.DisplayName(d);
            if (EdgeForm.Ask(name) is not { } edge) return;
            using var cts = new CancellationTokenSource();
            var form = new CodeForm(name, Pairing.Code(id.Fingerprint, d.Fingerprint));
            form.FormClosed += (_, _) => cts.Cancel();
            form.Show();
            var error = await Pairing.RequestAsync(id, d, edge, cts.Token);
            if (error != null)
            {
                if (!form.IsDisposed) form.Close();
                if (error != "cancelled") Notify($"Couldn't pair with {name}: {error}", true);
                return;
            }
            form.SetStatus($"{name} accepted. Are the codes the same?");
            if (!await form.Answer)
            {
                _ = Pairing.NotifyAsync(id, d, null);   // they accepted; undo it there
                return;
            }
            if (!form.IsDisposed) form.Close();
            Pairing.Save(d.Fingerprint, d.Alias, edge);
            var side = edge switch { Edge.Left => "left", Edge.Right => "right", Edge.Top => "top", _ => "bottom" };
            Notify($"Paired. Push the pointer off the {side} edge to use {name}. Ctrl+Alt+Home brings it back.", false);
        };
        async void SetAdminHelper(bool on)
        {
            var error = on ? await AdminHelper.InstallAsync() : await AdminHelper.UninstallAsync();
            if (error != null && on)
            {
                Notify($"Admin windows stay out of reach: {error}", true);
                return;
            }
            Settings.Current.AdminHelper = on;
            Settings.Current.Save();
            kvm?.UseHelper(on);
            Notify(on ? "Paired PCs can now use admin windows here" : "Admin windows are out of reach again", false);
        }
        panel.SetKvmEdge = (d, edge) =>
        {
            if (edge is { } e)
            {
                Pairing.Save(d.Fingerprint, Pairing.Find(d.Fingerprint)?.Alias ?? d.Alias, e);
                _ = Pairing.NotifyAsync(id, d, e);
            }
            else
            {
                Pairing.Remove(d.Fingerprint);
                _ = Pairing.NotifyAsync(id, d, null);
                Notify($"{DropPanel.DisplayName(d)} no longer shares this mouse and keyboard", false);
            }
        };

        card.WaveBack = (fingerprint, alias) =>
        {
            if (panel.Find(fingerprint) is { } d) panel.Wave?.Invoke(d);
            else Notify($"{alias} isn't nearby right now", true);
        };
        card.AnswerRequest = req =>
        {
            var device = panel.Find(req.Fingerprint) ?? new Device
            {
                Fingerprint = req.Fingerprint, Alias = req.Alias, Ip = req.Ip, Port = req.Port, Protocol = "https", DeviceType = "desktop",
            };
            using var dlg = new OpenFileDialog { Multiselect = true, Title = $"Send to {req.Alias}" };
            if (dlg.ShowDialog() == DialogResult.OK) panel.SendFiles(device, dlg.FileNames.ToList());
        };
        var thisPc = new ToolStripMenuItem($"This PC: {id.Alias}") { Enabled = false };
        SettingsForm? open = null;
        void ShowSettings()
        {
            if (open != null) { open.Activate(); return; }
            SettingsForm f;
            bool ok;
            try
            {
                f = open = new SettingsForm(IsAutostart(), () => InstallPackage(mayPrompt: true),
                    status => CheckForUpdates(manual: true, status),
                    new PcAccess(() => discovery.Devices, fp => kvm?.IsLinked(fp) == true,
                        d => panel.PairKvm?.Invoke(d),
                        (fp, d) =>
                        {
                            if (d != null) panel.SetKvmEdge?.Invoke(d, null);
                            else { Pairing.Remove(fp); Notify("Unpaired here. That PC isn't nearby, so unpair it there too.", false); }
                        }));
                ok = f.ShowDialog() == DialogResult.OK;
            }
            catch (Exception ex)
            {
                File.AppendAllText(Path.Combine(Identity.DataDir, "error.log"), $"{DateTime.Now:s} Settings: {ex}\n");
                Notify($"Couldn't open Settings: {ex.Message}", true);
                return;
            }
            finally { open?.Dispose(); open = null; }
            if (!ok) return;
            var s = Settings.Current;
            s.Alias = f.DeviceName == Environment.MachineName ? null : f.DeviceName;
            s.SaveDir = f.SaveDir == Settings.DefaultSaveDir ? null : f.SaveDir;
            s.ReceiveMode = f.ReceiveMode;
            s.Corner = f.Corner;
            s.Monitor = f.Monitor;
            s.Sound = f.Sound;
            s.AutoUpdate = f.AutoUpdate;
            s.DoNotDisturb = f.DoNotDisturb;
            if (f.AdminHelper != s.AdminHelper) SetAdminHelper(f.AdminHelper);
            s.Theme = f.Theme;
            s.ZoneStyle = f.ZoneStyle;
            s.OpenDelay = f.OpenDelay;
            quiet.Checked = s.DoNotDisturb;
            if (f.ForgetTrusted) s.Trusted.Clear();
            s.Save();
            SetAutostart(f.Autostart);
            if (id.Alias != f.DeviceName)
            {
                id.Alias = f.DeviceName;
                thisPc.Text = $"This PC: {id.Alias}";
                _ = discovery.AnnounceAsync(); // others pick up the new name
            }
            panel.Reposition();
        }
        panel.OpenSettings = ShowSettings;
        new Thread(() =>
        {
            while (openSettings.WaitOne()) panel.BeginInvoke(ShowSettings);
        }) { IsBackground = true }.Start();
        menu.Items.Add("Open panel", null, (_, _) => panel.ShowExpanded());
        menu.Items.Add("Refresh devices", null, (_, _) => _ = discovery.RefreshAsync());
        menu.Items.Add("Open Downloads", null, (_, _) => Process.Start("explorer.exe", $"\"{server.SaveDir}\""));
        menu.Items.Add(quiet);
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Check for updates", null, (_, _) => _ = CheckForUpdates(manual: true));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(thisPc);
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) panel.ShowExpanded(); };

        if (Process.GetProcessesByName("localsend_app").Length > 0)
            Notify("LocalSend is also running. Quit it so files come to LocalSend Drop instead.", true);

        // Windows marks new networks (an office Ethernet too) Public, where it may block everything
        // incoming. Name any Public network, once per change, and offer to make it Private.
        List<string> publicNets = [];
        bool checking = false, again = false;   // an event during a check runs one more check after it, never two at once
        async void CheckNetwork()
        {
            if (checking) { again = true; return; }
            checking = true;
            // The Windows network list is a COM service that can be slow: ask it off the UI thread.
            List<string> now;
            try { now = NetCheck.PublicNames(await Task.Run(NetCheck.Connected)); }
            catch (Exception e) { Diag.Log($"network check: {e}"); return; }
            finally
            {
                checking = false;
                if (again) { again = false; panel.BeginInvoke(CheckNetwork); }
            }
            now.Sort(StringComparer.Ordinal);   // Windows lists networks in no fixed order
            if (now.Count > 0 && !now.SequenceEqual(publicNets))
            {
                var which = now.Count == 1 ? $"“{now[0]}” is" : $"{string.Join(", ", now.Select(n => $"“{n}”"))} are";
                Notify($"{which} set to Public, so devices there may not find this PC. If you trust it, select here to make it Private.", true);
                publicWarning = now;
            }
            publicNets = now;
        }
        tray.BalloonTipClicked += async (_, _) =>
        {
            if (publicWarning is not { } warned) return;
            publicWarning = null;
            // The admin step changes every network that is Public now: only go ahead if that's still what the user saw.
            var now = NetCheck.PublicNames(await Task.Run(NetCheck.Connected));
            now.Sort(StringComparer.Ordinal);
            if (!now.SequenceEqual(warned)) { publicNets = []; CheckNetwork(); return; }
            if (await NetCheck.MakePrivateAsync() is { } why)
            {
                Notify($"Couldn't make it Private ({why}). Opening Settings.", true);
                NetCheck.OpenSettings();
            }
            else
            {
                Notify("Done. Devices on that network can find this PC now.", false);
                _ = discovery.RefreshAsync();
            }
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) =>
            _ = Task.Delay(3000).ContinueWith(_ => panel.BeginInvoke(CheckNetwork));
        _ = Task.Delay(5000).ContinueWith(_ => panel.BeginInvoke(CheckNetwork));

        // Updates: check shortly after start, then every 6 hours; install when idle.
        // status: where a manual check from Settings shows its progress; otherwise notifications.
        async Task CheckForUpdates(bool manual, Action<string>? status = null)
        {
            void Report(string text, bool error = false)
            {
                if (status != null) status(text);
                else if (manual || error) Notify(text, error);
            }
            status?.Invoke("Checking for updates…");
            string? version;
            try { version = await Updater.DownloadIfNewerAsync(); }
            catch (Exception ex)
            {
                if (manual) Report($"Couldn't check for updates: {ex.Message}", true);
                return;
            }
            if (version == null)
            {
                if (manual) Report($"You're up to date. {Updater.CurrentText} is the latest version.");
                return;
            }
            if (panel.Busy || server.Busy) Report($"Version {version} will install when the current transfer finishes");
            while (panel.Busy || server.Busy) await Task.Delay(TimeSpan.FromSeconds(20));
            Report($"Installing {version}. LocalSend Drop will restart.");
            await Task.Delay(1500);
            if (await Updater.ApplyAsync() is { } error) Report($"Couldn't update to {version}: {error}", true);
            else if (!Packaging.IsPackaged) Application.Exit();
        }
        var updateTimer = new System.Windows.Forms.Timer { Interval = (int)TimeSpan.FromHours(6).TotalMilliseconds };
        updateTimer.Tick += (_, _) => { if (Settings.Current.AutoUpdate) _ = CheckForUpdates(manual: false); };
        updateTimer.Start();
        // Windows only restarts the app after an update if it ran for a minute or more.
        _ = Task.Delay(TimeSpan.FromSeconds(75)).ContinueWith(_ =>
            panel.BeginInvoke(() => { if (Settings.Current.AutoUpdate) _ = CheckForUpdates(manual: false); }));

        if (updated) Notify($"Updated to {Updater.CurrentText}", false);

        panel.Show();
        Clip.CleanUp();
        Shortcuts = panel.RegisterHotkeys();
        panel.Hotkey += key =>
        {
            if (key == 1) Clip.SendClipboard(panel, Notify);
            else if (key == 2) Clip.Screenshot(panel, Notify);
        };
        if (share != null) panel.BeginInvoke(() => panel.ShowShare(share));
        else if (shareText != null) panel.BeginInvoke(() => panel.ShowShareText(shareText));
        // Started from the taskbar list: give discovery a moment to find the device.
        if (sendTo != null) _ = Task.Delay(4000).ContinueWith(_ => panel.BeginInvoke(() => panel.PickAndSend(sendTo)));
        Application.Run();
        kvm?.Dispose();
        tray.Visible = false;
        discovery.Dispose();
        server.DisposeAsync().AsTask().Wait(2000);
        return 0;
    }

    /// <summary>Whether Ctrl+Alt+S and Ctrl+Alt+Shift+S could be registered (another app may own them).</summary>
    public static (bool Clipboard, bool Screenshot) Shortcuts { get; private set; }

    internal static (Discovery, Server) StartNetwork(Identity id)
    {
        var discovery = new Discovery(id);
        var server = new Server(id, discovery);
        server.StartAsync().GetAwaiter().GetResult();
        discovery.HttpPort = server.Port;
        discovery.Start();
        return (discovery, server);
    }

    static bool IsElevated()
    {
        using var wi = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(wi).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Restarts via Explorer (which runs unelevated). Returns false if we just tried.</summary>
    static bool RelaunchUnelevated()
    {
        var marker = Path.Combine(Path.GetTempPath(), "LocalSendDrop.relaunch");
        // With UAC off Explorer is elevated too; don't loop forever.
        if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromSeconds(15)) return false;
        File.WriteAllText(marker, "");
        Process.Start("explorer.exe", $"\"{Environment.ProcessPath}\"");
        return true;
    }

    static bool IsAutostart()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunName) is string;
    }

    static void SetAutostart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(RunName, Packaging.LaunchCommand);
        else k.DeleteValue(RunName, false);
    }

    /// <summary>Diagnostics: `LocalSendDrop.exe --list` prints the devices it can see.</summary>
    static int ListDevices()
    {
        var id = Identity.LoadOrCreate();
        var (d, server) = StartNetwork(id);
        Thread.Sleep(5000);
        Console.WriteLine($"me: {id.Alias} fp={id.Fingerprint[..12]}… https={d.HttpPort}");
        foreach (var dev in d.Devices)
            Console.WriteLine($"{dev.Alias}\t{dev.DeviceType}\t{dev.BaseUrl}\tfp={dev.Fingerprint[..Math.Min(12, dev.Fingerprint.Length)]}");
        if (d.Devices.Count == 0) Console.WriteLine("(no devices found)");
        d.Dispose();
        server.DisposeAsync().AsTask().Wait(2000);
        return 0;
    }

    /// <summary>Diagnostics: `LocalSendDrop.exe --send <path> <alias>` sends without the UI.</summary>
    static int SendCli(string path, string alias)
    {
        var id = Identity.LoadOrCreate();
        var (d, server) = StartNetwork(id);
        Thread.Sleep(4000);
        var target = d.Devices.FirstOrDefault(x => x.Alias.Contains(alias, StringComparison.OrdinalIgnoreCase));
        if (target == null) { Console.WriteLine($"no device matching '{alias}'"); return 2; }
        Console.WriteLine($"-> {target.Alias} {target.BaseUrl}");
        var progress = new SyncProgress(p => Console.WriteLine(p.Item1));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var r = Sender.SendAsync(id, d.HttpPort, target, Sender.FromPaths([path]), () => null, progress, cts.Token)
                .GetAwaiter().GetResult();
            Console.WriteLine("RESULT: " + r);
            return 0;
        }
        catch (Exception ex) { Console.WriteLine("FAILED: " + ex.GetType().Name + ": " + ex.Message); return 1; }
        finally { d.Dispose(); server.DisposeAsync().AsTask().Wait(2000); }
    }

    sealed class SyncProgress(Action<(string, double?)> on) : IProgress<(string, double?)>
    {
        public void Report((string, double?) value) => on(value);
    }
}
