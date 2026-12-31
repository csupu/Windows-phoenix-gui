using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

internal static class Theme {
    internal static readonly Color Back = Color.FromArgb(24, 22, 26);
    internal static readonly Color Card = Color.FromArgb(37, 34, 40);
    internal static readonly Color Line = Color.FromArgb(66, 61, 71);
    internal static readonly Color Text = Color.FromArgb(243, 239, 236);
    internal static readonly Color Muted = Color.FromArgb(178, 170, 176);
    internal static readonly Color Disabled = Color.FromArgb(145, 138, 145);
    internal static readonly Color Ember = Color.FromArgb(255, 138, 76);
    internal static readonly Color Good = Color.FromArgb(111, 207, 151);
    internal static readonly Color Bad = Color.FromArgb(255, 122, 122);

    internal static Font Font(float size, bool bold) {
        return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size, FontStyle.Regular, GraphicsUnit.Point);
    }

    internal static Button Button(string text, bool primary) {
        Button b = new Button {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(14, 6, 14, 6), Margin = new Padding(0, 0, 10, 0), UseVisualStyleBackColor = false,
            Font = Font(primary ? 11F : 9.75F, primary), Cursor = Cursors.Hand,
            BackColor = primary ? Ember : Card, ForeColor = primary ? Back : Theme.Text
        };
        b.FlatAppearance.BorderColor = primary ? Ember : Line;
        // Windows draws disabled text almost black, which cannot be read on a dark button.
        b.Paint += (o, e) => {
            if (b.Enabled) return;
            Rectangle inside = Rectangle.Inflate(b.ClientRectangle, -2, -2);
            using (SolidBrush fill = new SolidBrush(b.BackColor)) e.Graphics.FillRectangle(fill, inside);
            TextRenderer.DrawText(e.Graphics, b.Text, b.Font, inside, Disabled, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        };
        b.EnabledChanged += delegate {
            b.BackColor = b.Enabled && primary ? Ember : Card;
            b.FlatAppearance.BorderColor = b.Enabled && primary ? Ember : Line;
        };
        return b;
    }

    internal static Label Label(string text, float size, bool bold, Color color) {
        return new Label { Text = text, AutoSize = true, Font = Font(size, bold), ForeColor = color, Margin = new Padding(0, 0, 0, 4), UseMnemonic = false };
    }

    internal static LinkLabel Link(string text, Action click) {
        LinkLabel l = new LinkLabel {
            Text = text, AutoSize = true, Font = Font(9F, false), LinkColor = Muted, ActiveLinkColor = Ember,
            LinkBehavior = LinkBehavior.HoverUnderline, Margin = new Padding(0, 0, 18, 0)
        };
        l.LinkClicked += delegate { click(); };
        return l;
    }
}

internal sealed class MainWindow : Form {
    private const string OpenMutex = @"Local\PhoenixReady.Window";

    private readonly Label headline = Theme.Label("Checking Discord...", 15F, true, Theme.Text);
    private readonly Label detail = Theme.Label("", 9.75F, false, Theme.Muted);
    private readonly Button primary = Theme.Button("Install", true);
    private readonly Button restore = Theme.Button("Restore original", false);
    private readonly Button regular = Theme.Button("Open Vencord", false);
    private readonly ProgressBar progress = new ProgressBar { Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Height = 6, Dock = DockStyle.Fill };
    private readonly CheckBox keepPatched, autoUpdate, experiments, launch;
    private readonly TextBox log = new TextBox {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Theme.Card,
        ForeColor = Theme.Muted, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9F), TabStop = false,
        AccessibleName = "Activity"
    };
    private const int SmallHeight = 372, LogHeight = 200;
    private readonly Panel logBox = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(12, 10, 6, 10), Margin = new Padding(0, 10, 0, 12), Visible = false };
    private readonly LinkLabel logLink;
    private readonly Button updateButton = Theme.Button("Restart to update", false);
    private readonly Panel dot = new Panel { Width = 14, Height = 14, Margin = new Padding(2, 10, 12, 0) };
    private Color dotColor = Theme.Muted;
    private DiscordInfo info;
    private string downloaded;
    private bool working;

    internal static bool IsOpen() {
        Mutex m;
        if (!Mutex.TryOpenExisting(OpenMutex, out m)) return false;
        m.Dispose();
        return true;
    }

    internal static Icon AppIcon() {
        try { return Icon.ExtractAssociatedIcon(App.CurrentExe) ?? SystemIcons.Application; }
        catch (Exception) { return SystemIcons.Application; }
    }

    internal static int Run() {
        bool first;
        using (Mutex m = new Mutex(true, OpenMutex, out first)) {
            if (!first) {
                MessageBox.Show(App.Name + " is already open.", App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            Updater.CleanUp();
            Application.Run(new MainWindow());
        }
        return 0;
    }

    internal static int RunUninstall() {
        if (MessageBox.Show("This closes Discord, puts the original back, and removes " + App.Name + ".\n\nContinue?",
                "Uninstall " + App.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;
        try {
            Installer.Uninstall();
            MessageBox.Show(App.Name + " was removed and Discord is back to normal.", App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        } catch (Exception e) {
            Log.Write("ERROR: " + e.Message);
            ReportForm.Open(null, CrashReporter.Write("Uninstall failed", e.ToString()), e.Message);
            return 2;
        }
    }

    internal MainWindow() {
        State state = State.Load();
        Text = App.Name;
        Icon = AppIcon();
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.Font(9.75F, false);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(580, SmallHeight);
        MinimumSize = new Size(520, 407);
        StartPosition = FormStartPosition.CenterScreen;

        keepPatched = Option("Patch again automatically when Discord updates", state.KeepPatched);
        autoUpdate = Option("Update " + App.Name + " automatically", state.AutoUpdate);
        experiments = Option("Show Discord's hidden Experiments in Phoenix (can break it, account risk)", state.Experiments);
        launch = Option("Open Discord when finished", true);
        keepPatched.CheckedChanged += delegate { SaveSettings(); };
        experiments.CheckedChanged += delegate { NamePrimary(); };
        autoUpdate.CheckedChanged += delegate { SaveSettings(); };

        TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(26, 22, 26, 16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        FlowLayoutPanel status = Row(0);
        status.WrapContents = false;
        dot.Paint += (s, e) => {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(dotColor)) e.Graphics.FillEllipse(b, 0, 0, dot.Width - 1, dot.Height - 1);
        };
        status.Controls.Add(dot);
        status.Controls.Add(headline);
        Add(root, status);
        detail.MaximumSize = new Size(520, 0);
        detail.Margin = new Padding(0, 0, 0, 16);
        Add(root, detail);

        FlowLayoutPanel buttons = Row(14);
        buttons.Controls.Add(primary);
        buttons.Controls.Add(restore);
        regular.Visible = false;
        buttons.Controls.Add(regular);
        updateButton.Visible = false;
        buttons.Controls.Add(updateButton);
        Add(root, buttons);
        progress.Margin = new Padding(0, 0, 0, 14);
        Add(root, progress);

        Add(root, keepPatched);
        Add(root, autoUpdate);
        Add(root, experiments);
        Add(root, launch);

        logBox.Controls.Add(log);
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.Controls.Add(logBox);

        Label risk = Theme.Label("Unofficial. Changing the Discord app can break Discord's Terms of Service, so your account carries the risk.",
                                 9F, false, Theme.Muted);
        risk.MaximumSize = new Size(520, 0);
        risk.Margin = new Padding(0, 0, 0, 10);
        Add(root, risk);

        FlowLayoutPanel links = Row(0);
        logLink = Theme.Link("Show activity", () => ShowActivity(!logBox.Visible));
        links.Controls.Add(logLink);
        links.Controls.Add(Theme.Link("Check for updates", () => CheckForUpdate(true)));
        links.Controls.Add(Theme.Link("Problem reports", ShowReports));
        links.Controls.Add(Theme.Link("Source code", () => Process.Start(App.RepoUrl)));
        links.Controls.Add(Theme.Label("Version " + App.Version, 9F, false, Theme.Muted));
        Add(root, links);
        Controls.Add(root);

        primary.Click += delegate { OnPrimary(); };
        restore.Click += delegate { OnRestore(); };
        regular.Click += delegate { Work("Opening regular Discord...", Discord.LaunchRegular, Inspect); };
        updateButton.Click += delegate { ApplyUpdate(); };
        AcceptButton = primary;
        Log.Written += OnLog;
        FormClosed += delegate { Log.Written -= OnLog; };
        FormClosing += (s, e) => {
            // Stopping halfway is safe for Discord.exe, but would leave the settings half done.
            if (working && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; ShowActivity(true); Log.Write("Still working. This closes when it is done."); }
        };
        Shown += delegate {
            Inspect();
            if (Installer.IsSetUp()) Installer.ApplyBackgroundSetting(State.Load()); // An update may have stopped it.
            if (autoUpdate.Checked) CheckForUpdate(false);
            OfferUnseenReport();
        };
        SetWorking(true);
    }

    private static CheckBox Option(string text, bool on) {
        return new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 0, 0, 6), Font = Theme.Font(9.75F, false) };
    }

    private static FlowLayoutPanel Row(int bottom) {
        return new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, bottom) };
    }

    private static void Add(TableLayoutPanel root, Control c) {
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(c);
    }

    private void ShowActivity(bool on) {
        if (logBox.Visible == on) return;
        int change = (int)(LogHeight * CurrentAutoScaleDimensions.Height / 96F);
        logBox.Visible = on;
        logLink.Text = on ? "Hide activity" : "Show activity";
        Height += on ? change : -change;
    }

    private void OnLog(string line) {
        OnWindow(() => log.AppendText(line + Environment.NewLine));
    }

    // Runs on the window's thread, and does nothing once the window has closed.
    private void OnWindow(Action a) {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }
        catch (InvalidOperationException) { }
    }

    private void SetWorking(bool on) {
        working = on;
        progress.Visible = on;
        primary.Enabled = regular.Enabled = updateButton.Enabled = keepPatched.Enabled = autoUpdate.Enabled = experiments.Enabled = !on;
        restore.Enabled = !on && info != null && info.Status == PatchStatus.Patched;
        UseWaitCursor = on;
    }

    private void Show(string title, string text, Color color) {
        headline.Text = title;
        detail.Text = text;
        dotColor = color;
        dot.Invalidate();
    }

    // Runs work off the window's thread. Expected problems are explained; unexpected ones also open a report.
    private void Work(string title, Action work, Action done) {
        SetWorking(true);
        Show(title, "This usually takes a few seconds.", Theme.Ember);
        ThreadPool.QueueUserWorkItem(delegate {
            Exception error = null;
            string report = null;
            try { work(); }
            catch (Exception e) {
                error = e;
                Log.Write("ERROR: " + e.Message);
                try { report = CrashReporter.Write("Failed: " + title.TrimEnd('.'), e.ToString()); } catch (IOException) { }
            }
            GC.Collect(); // Lets go of the 500 MB program image.
            OnWindow(() => {
                SetWorking(false);
                if (error == null) { done(); return; }
                Show("That did not work", error.Message, Theme.Bad);
                if (report == null) return;
                MarkSeen(report);
                if (!(error is PatchException)) ReportForm.Open(this, report, error.Message);
            });
        });
    }

    private void Inspect() {
        DiscordInfo result = null;
        Work("Checking Discord...", () => result = Discord.Inspect(null), () => {
            info = result;
            SetWorking(false);
            bool installed = Installer.IsSetUp();
            bool vencord = Discord.HasVencord() || installed && State.Load().Vencord;
            regular.Visible = vencord && info.Status == PatchStatus.Patched && installed;
            switch (info.Status) {
                case PatchStatus.NotFound:
                    Show("Phoenix is not on this PC yet", "Get Phoenix asks Discord's own launcher to download it. Discord will close and reopen.", Theme.Muted);
                    primary.Text = "Get Phoenix";
                    break;
                case PatchStatus.Unpatched:
                    Show("Ready to install", info.Build + " was found. " + (vencord
                        ? "Vencord can't run in Phoenix, so it stays in regular Discord and Phoenix gets its own shortcut."
                        : "Discord will close, and the original is kept as a backup."), Theme.Ember);
                    primary.Text = "Install";
                    break;
                case PatchStatus.Patched:
                    Show("Phoenix is patched", info.Build + (installed ? vencord ? " is ready to use. Vencord is still in regular Discord. Opening one closes the other." : " is ready to use." : " is patched, but " + App.Name + " is not set up to keep it that way."), Theme.Good);
                    NamePrimary();
                    break;
                default:
                    Show("This Discord build is not supported", info.Message, Theme.Bad);
                    primary.Text = "Check again";
                    break;
            }
        });
    }

    // A changed Experiments choice needs a new patch, so the button says so instead of closing Discord right away.
    private bool ExperimentsChanged() {
        return info != null && info.Status == PatchStatus.Patched && Installer.IsSetUp() && experiments.Checked != State.Load().Experiments;
    }

    private void NamePrimary() {
        if (info == null || info.Status != PatchStatus.Patched) return;
        primary.Text = !Installer.IsSetUp() ? "Finish setup" : ExperimentsChanged() ? "Apply change" : State.Load().Vencord ? "Open Phoenix" : "Open Discord";
    }

    private void OnPrimary() {
        bool start = launch.Checked;
        if (info == null || info.Status == PatchStatus.Unsupported) { Inspect(); return; }
        if (info.Status == PatchStatus.NotFound) { Work("Getting Phoenix...", Installer.GetPhoenix, Inspect); return; }
        if (info.Status == PatchStatus.Patched && Installer.IsSetUp() && !ExperimentsChanged()) {
            Work("Opening Discord...", () => { if (State.Load().Vencord) Discord.Close(); Discord.Launch(info.Folder); }, Inspect);
            return;
        }
        SaveSettings();
        bool show = experiments.Checked;
        State.Update(s => s.Experiments = show);
        Work("Installing...", () => Installer.Install(null, start), Inspect);
    }

    private void OnRestore() {
        if (MessageBox.Show(this, "Discord will close and go back to the original version. Automatic patching will be turned off.",
                "Restore original Discord", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        bool start = launch.Checked;
        Work("Restoring...", () => Installer.Restore(null, start), Inspect);
    }

    private void SaveSettings() {
        bool keep = keepPatched.Checked, update = autoUpdate.Checked;
        State s = State.Update(x => { x.KeepPatched = keep; x.AutoUpdate = update; });
        if (Installer.IsSetUp()) Installer.ApplyBackgroundSetting(s);
    }

    // ---- updates --------------------------------------------------------------------------------------------

    private void CheckForUpdate(bool asked) {
        if (asked) ShowActivity(true);
        ThreadPool.QueueUserWorkItem(delegate {
            try {
                UpdateInfo update = Updater.Check();
                if (update == null) { if (asked) Log.Write("You have the newest version (" + App.Version + ")."); return; }
                Log.Write("Version " + update.Version + " is available.");
                string file = Updater.Fetch(update);
                OnWindow(() => {
                    downloaded = file;
                    updateButton.Text = "Restart to get " + update.Version;
                    updateButton.Visible = true;
                });
            } catch (Exception e) {
                Log.Write("Update check failed: " + e.Message);
            }
        });
    }

    private void ApplyUpdate() {
        Work("Updating...", () => {
            Installer.StopBackground();
            Updater.ApplyAndRestart(downloaded, "gui --after " + Process.GetCurrentProcess().Id);
        }, () => { working = false; Close(); });
    }

    // ---- reports --------------------------------------------------------------------------------------------

    private static void MarkSeen(string path) {
        string name = Path.GetFileName(path);
        State.Update(s => s.LastSeenReport = name);
    }

    private void OfferUnseenReport() {
        try { CrashReporter.CollectDiscordCrashes(); }
        catch (Exception e) { Log.Write("Windows crash log could not be read: " + e.Message); }
        string[] all = CrashReporter.Reports();
        if (all.Length == 0 || string.CompareOrdinal(Path.GetFileName(all[0]), State.Load().LastSeenReport) <= 0) return;
        MarkSeen(all[0]);
        ReportForm.Open(this, all[0], "Something went wrong since you last opened " + App.Name);
    }

    private void ShowReports() {
        string[] all = CrashReporter.Reports();
        if (all.Length == 0) { ShowActivity(true); Log.Write("No problem reports. That is a good thing."); return; }
        MarkSeen(all[0]);
        ReportForm.Open(this, all[0], "Latest problem report");
    }
}

internal sealed class ReportForm : Form {
    internal static void Open(IWin32Window owner, string path, string title) {
        using (ReportForm f = new ReportForm(path, title)) f.ShowDialog(owner);
    }

    internal ReportForm(string path, string title) {
        string report = File.ReadAllText(path);
        Text = App.Name + " report";
        Icon = MainWindow.AppIcon();
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = Theme.Font(9.75F, false);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(620, 480);
        MinimumSize = new Size(520, 380);
        StartPosition = FormStartPosition.CenterScreen;

        TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(24, 20, 24, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Label heading = Theme.Label(title, 13F, true, Theme.Text);
        heading.MaximumSize = new Size(560, 0);
        Label note = Theme.Label("Nothing has been sent. Send report opens a public GitHub issue for you to check first. Your user name and PC name are removed.",
                                 9.75F, false, Theme.Muted);
        note.MaximumSize = new Size(560, 0);
        note.Margin = new Padding(0, 0, 0, 12);
        TextBox text = new TextBox {
            Text = report.Replace("\r\n", "\n").Replace("\n", Environment.NewLine), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
            BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9F),
            Margin = new Padding(0, 0, 0, 14), AccessibleName = "Report"
        };
        text.Select(0, 0);
        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        Button send = Theme.Button("Send report", true), copy = Theme.Button("Copy", false),
               folder = Theme.Button("Open folder", false), close = Theme.Button("Close", false);
        send.Click += delegate { CopyText(report); Process.Start(CrashReporter.IssueUrl(report)); };
        copy.Click += delegate { if (CopyText(report)) copy.Text = "Copied"; };
        folder.Click += delegate { Process.Start("explorer.exe", "/select,\"" + path + "\""); };
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        buttons.Controls.AddRange(new Control[] { send, copy, folder, close });
        root.Controls.Add(heading);
        root.Controls.Add(note);
        root.Controls.Add(text);
        root.Controls.Add(buttons);
        Controls.Add(root);
        ActiveControl = send;
    }

    private static bool CopyText(string text) {
        try { Clipboard.SetText(text); return true; }
        catch (System.Runtime.InteropServices.ExternalException) { return false; } // Another program is holding the clipboard.
    }
}
