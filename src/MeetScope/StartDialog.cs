namespace MeetScope;

public sealed class StartOptions
{
    public string Title { get; init; } = "";
    /// <summary>Title is the untouched date/time suggestion (not added to the folder name).</summary>
    public bool AutoTitle { get; init; }
    public bool CaptureWindow { get; init; }
    public Screen? Monitor { get; init; }
    public IntPtr WindowHandle { get; init; }
    public string WindowTitle { get; init; } = "";
    public bool Mic { get; init; }
    public bool Speaker { get; init; }
    public string Language { get; init; } = "auto";
    public string OutputFolder { get; init; } = "";

    public LastStart ToLast() => new()
    {
        Title = Title,
        Source = CaptureWindow ? "window" : "screen",
        Monitor = Monitor?.DeviceName ?? "",
        WindowTitle = WindowTitle,
        Mic = Mic,
        Speaker = Speaker,
        Language = Language,
    };
}

/// <summary>Small start dialog, pre-filled with the last used options.</summary>
sealed class StartDialog : Form
{
    static readonly (string Code, string Name)[] Languages =
    [
        ("auto", "Auto-detect"), ("en", "English"), ("hi", "Hindi"), ("bn", "Bengali"),
        ("ta", "Tamil"), ("te", "Telugu"), ("mr", "Marathi"), ("gu", "Gujarati"),
        ("kn", "Kannada"), ("ml", "Malayalam"), ("pa", "Punjabi"), ("ur", "Urdu"),
        ("de", "German"), ("fr", "French"), ("es", "Spanish"), ("ja", "Japanese"),
    ];

    readonly TextBox _title = new() { Dock = DockStyle.Fill };
    readonly RadioButton _rScreen = new() { Text = "Screen", AutoSize = true };
    readonly RadioButton _rWindow = new() { Text = "Window", AutoSize = true };
    readonly ComboBox _monitor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _window = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly CheckBox _mic = new() { Text = "Microphone (you)", AutoSize = true };
    readonly CheckBox _speaker = new() { Text = "Speaker (others)", AutoSize = true };
    readonly ComboBox _lang = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly List<(IntPtr Handle, string Title)> _windows = Native.ListWindows();

    public StartOptions? Options { get; private set; }
    string _suggested = "";

    /// <summary>e.g. "Afternoon meeting - Mon 30 Nov 2026, 14:05"</summary>
    static string SuggestTitle(DateTime now)
    {
        var part = now.Hour switch { < 12 => "Morning", < 17 => "Afternoon", _ => "Evening" };
        return $"{part} meeting - {now.ToString("ddd dd MMM yyyy, HH:mm", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    public StartDialog(AppConfig cfg)
    {
        Text = "MeetScope - Start recording";
        Icon = Assets.Icon("meetscope.ico", SystemInformation.SmallIconSize);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(10);
        Font = SystemFonts.MessageBoxFont ?? Font;

        var last = cfg.Last;

        // Meeting
        var gMeeting = Group("Meeting");
        var tMeeting = Table(2);
        tMeeting.Controls.Add(Label("Title"), 0, 0);
        tMeeting.Controls.Add(_title, 1, 0);
        tMeeting.Controls.Add(Label("Language"), 0, 1);
        tMeeting.Controls.Add(_lang, 1, 1);
        tMeeting.Controls.Add(Label("Save to"), 0, 2);
        tMeeting.Controls.Add(FolderRow(cfg.OutputFolder), 1, 2);
        gMeeting.Controls.Add(tMeeting);
        _suggested = SuggestTitle(DateTime.Now);
        _title.Text = _suggested;
        Shown += (_, _) => { _title.Focus(); _title.SelectAll(); };
        foreach (var l in Languages) _lang.Items.Add(l.Name);
        _lang.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == last.Language));

        // Capture
        var gCapture = Group("Capture");
        var tCapture = Table(2);
        tCapture.Controls.Add(_rScreen, 0, 0);
        tCapture.Controls.Add(_monitor, 1, 0);
        tCapture.Controls.Add(_rWindow, 0, 1);
        tCapture.Controls.Add(_window, 1, 1);
        gCapture.Controls.Add(tCapture);
        var screens = Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
            _monitor.Items.Add($"Monitor {i + 1}{(screens[i].Primary ? " (primary)" : "")} - {screens[i].Bounds.Width}x{screens[i].Bounds.Height}");
        int mi = Array.FindIndex(screens, s => s.DeviceName == last.Monitor);
        _monitor.SelectedIndex = mi >= 0 ? mi : Math.Max(0, Array.FindIndex(screens, s => s.Primary));
        foreach (var w in _windows) _window.Items.Add(w.Title.Length > 70 ? w.Title[..70] + "..." : w.Title);
        int wi = _windows.FindIndex(w => w.Title == last.WindowTitle);
        if (wi < 0) wi = _windows.FindIndex(w => LooksLikeMeeting(w.Title));
        if (_windows.Count > 0) _window.SelectedIndex = Math.Max(0, wi);
        _rWindow.Enabled = _windows.Count > 0;
        (last.Source == "window" && _windows.Count > 0 ? _rWindow : _rScreen).Checked = true;
        _rScreen.CheckedChanged += (_, _) => SyncEnabled();
        SyncEnabled();

        // Audio
        var gAudio = Group("Audio");
        var fAudio = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(4) };
        fAudio.Controls.Add(_mic);
        fAudio.Controls.Add(_speaker);
        gAudio.Controls.Add(fAudio);
        _mic.Checked = last.Mic;
        _speaker.Checked = last.Speaker;

        // Buttons (text then icon)
        var start = StyledButton("Start", primary: true);
        start.DialogResult = DialogResult.OK;
        start.Image = Assets.Scaled("play-white.png", 16);
        start.TextImageRelation = TextImageRelation.TextBeforeImage;
        var cancel = StyledButton("Cancel", primary: false);
        cancel.DialogResult = DialogResult.Cancel;
        var stamp = new PictureBox
        {
            Image = Stamp.Faded(28),
            SizeMode = PictureBoxSizeMode.AutoSize,
            Margin = new Padding(3, 0, 10, 0),
            Anchor = AnchorStyles.None,
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(start);
        buttons.Controls.Add(stamp);
        AcceptButton = start;
        CancelButton = cancel;

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        root.Controls.Add(gMeeting);
        root.Controls.Add(gCapture);
        root.Controls.Add(gAudio);
        root.Controls.Add(buttons);
        Controls.Add(root);

        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            var folder = _folder.Text.Trim();
            try
            {
                if (folder.Length == 0) throw new IOException("Choose a folder.");
                Directory.CreateDirectory(folder);
                var probe = Path.Combine(folder, ".meetscope-write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Cannot save to this folder:\n{ex.Message}", "MeetScope", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
                DialogResult = DialogResult.None;
                return;
            }
            Options = Build();
        };
    }

    static bool LooksLikeMeeting(string title) =>
        title.Contains("Teams", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Zoom", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Meet", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Webex", StringComparison.OrdinalIgnoreCase);

    void SyncEnabled()
    {
        _monitor.Enabled = _rScreen.Checked;
        _window.Enabled = _rWindow.Checked;
    }

    StartOptions Build()
    {
        var screens = Screen.AllScreens;
        var win = _rWindow.Checked && _window.SelectedIndex >= 0 ? _windows[_window.SelectedIndex] : (IntPtr.Zero, "");
        return new StartOptions
        {
            Title = _title.Text.Trim().Length > 0 ? _title.Text.Trim() : _suggested,
            AutoTitle = _title.Text.Trim().Length == 0 || _title.Text.Trim() == _suggested,
            CaptureWindow = _rWindow.Checked,
            Monitor = screens[Math.Clamp(_monitor.SelectedIndex, 0, screens.Length - 1)],
            WindowHandle = win.Item1,
            WindowTitle = win.Item2,
            Mic = _mic.Checked,
            Speaker = _speaker.Checked,
            Language = Languages[Math.Max(0, _lang.SelectedIndex)].Code,
            OutputFolder = _folder.Text.Trim(),
        };
    }

    static readonly Color Accent = Color.FromArgb(30, 58, 110);
    readonly TextBox _folder = new() { Dock = DockStyle.Fill };

    Control FolderRow(string current)
    {
        _folder.Text = current;
        var browse = new Button
        {
            Text = "Browse",
            Image = Assets.Scaled("folder.png", 16),
            TextImageRelation = TextImageRelation.TextBeforeImage,
            AutoSize = true,
            Margin = new Padding(6, 2, 0, 2),
        };
        browse.Click += (_, _) =>
        {
            using var fb = new FolderBrowserDialog
            {
                Description = "Folder where MeetScope saves meetings",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(_folder.Text) ? _folder.Text : "",
                ShowNewFolderButton = true,
            };
            if (fb.ShowDialog(this) == DialogResult.OK) _folder.Text = fb.SelectedPath;
        };
        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.Controls.Add(_folder, 0, 0);
        t.Controls.Add(browse, 1, 0);
        return t;
    }

    /// <summary>Primary = filled accent button; secondary = outlined.</summary>
    internal static Button StyledButton(string text, bool primary)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(96, 32),
            Padding = new Padding(10, 2, 10, 2),
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
        };
        if (primary)
        {
            b.BackColor = Accent;
            b.ForeColor = Color.White;
            b.Font = new Font(SystemFonts.MessageBoxFont ?? b.Font, FontStyle.Bold);
            b.FlatAppearance.BorderColor = Accent;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 82, 150);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(22, 44, 84);
        }
        else
        {
            b.BackColor = Color.White;
            b.ForeColor = Accent;
            b.FlatAppearance.BorderColor = Color.FromArgb(160, 170, 185);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(236, 241, 248);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(220, 228, 240);
        }
        return b;
    }

    static GroupBox Group(string text) => new()
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8), MinimumSize = new Size(540, 0),
    };

    static TableLayoutPanel Table(int cols)
    {
        var t = new TableLayoutPanel { ColumnCount = cols, AutoSize = true, Dock = DockStyle.Fill };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }

    static Label Label(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) };
}
