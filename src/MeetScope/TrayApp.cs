using System.Diagnostics;

namespace MeetScope;

/// <summary>System tray icon: Start/Stop recording (toggle), (Re)Build a saved meeting, Exit.</summary>
sealed class TrayApp : ApplicationContext
{
    readonly AppConfig _cfg = AppConfig.Load();
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _toggle, _rebuild, _exit;
    readonly Icon _idle, _recording, _processing;
    readonly Bitmap? _playImg = Assets.Scaled("play.png", 16), _stopImg = Assets.Scaled("stop.png", 16);
    RecordingSession? _session;
    int _processingCount;
    string? _lastReady;   // what a click on the latest toast opens (null = nothing)

    Toasts? _toasts;

    /// <summary>Windows toast with a category icon: Info, Success, Warning (needs attention), Error (failed).</summary>
    void Notify(ToastLevel level, string title, string text, string? clickOpens = null)
    {
        _lastReady = clickOpens;
        _toasts?.Show(level, title, text, clickOpens);
    }
    SavingDialog? _saving;
    bool _exiting;
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    readonly Control _ui = new();

    public TrayApp(EventWaitHandle alreadyRunning)
    {
        _ = _ui.Handle; // marshal background updates onto the UI thread
        _idle = LoadIcon("tray-idle.ico");
        _recording = LoadIcon("tray-recording.ico");
        _processing = LoadIcon("tray-processing.ico");

        _toggle = new ToolStripMenuItem("Start recording", null, (_, _) => Toggle());
        _rebuild = new ToolStripMenuItem("(Re)Build", Assets.Scaled("rebuild.png", 16), (_, _) => Rebuild());
        _exit = new ToolStripMenuItem("Exit", Assets.Scaled("exit.png", 16), (_, _) => Exit());
        var menu = new ContextMenuStrip { ImageScalingSize = _playImg?.Size ?? new Size(16, 16) };
        menu.Items.AddRange([_toggle, _rebuild, new ToolStripSeparator(), _exit]);

        _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.BalloonTipClicked += (_, _) => Reveal(_lastReady);
        _toasts = new Toasts(_tray, target => { if (target != null) _ui.BeginInvoke(() => Reveal(target)); });
        _tray.DoubleClick += (_, _) => { if (_saving is { IsDisposed: false }) { _saving.Show(); _saving.Activate(); } };
        _tick.Tick += (_, _) => UpdateState();
        UpdateState();

        Notify(ToastLevel.Info, "MeetScope started", "Right-click the MeetScope icon in the tray to start recording.");

        // a second launch signals this instance instead of starting another one
        ThreadPool.RegisterWaitForSingleObject(alreadyRunning, (_, _) => _ui.BeginInvoke(() =>
            Notify(ToastLevel.Warning, "MeetScope is already running",
                _session != null ? "A recording is in progress. Use the tray icon to stop it."
                : _processingCount > 0 ? $"{_jobLabel} is in progress. Double-click the tray icon to view it."
                : "Only one MeetScope can run. Right-click its icon in the tray.")),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    static Icon LoadIcon(string name)
    {
        try { return Assets.Icon(name, SystemInformation.SmallIconSize); }
        catch { return SystemIcons.Application; }
    }

    void Toggle()
    {
        if (_session == null) Start();
        else Stop();
    }

    void Start()
    {
        if (_processingCount > 0) return; // one meeting at a time: wait until the previous one is saved
        using var dlg = new StartDialog(_cfg);
        if (dlg.ShowDialog() != DialogResult.OK || dlg.Options == null) return;
        _cfg.Last = dlg.Options.ToLast();
        _cfg.OutputFolder = dlg.Options.OutputFolder;
        _cfg.Save();
        try
        {
            _session = new RecordingSession(_cfg, dlg.Options);
            _session.Notice = (warn, msg) => _ui.BeginInvoke(() =>
                Notify(warn ? ToastLevel.Warning : ToastLevel.Info, warn ? "Screenshots paused" : "Screenshots resumed", msg));
            _session.Start();
            _tick.Start();
            var o = dlg.Options;
            var what = new List<string> { o.CaptureWindow ? "window" : "screen" };
            if (_session.HasMic) what.Add("microphone");
            if (_session.HasSpeaker) what.Add("speaker");
            if (_session.StartWarnings.Count > 0)
                Notify(ToastLevel.Warning, "Recording started with problems", string.Join("\n", _session.StartWarnings));
            else
                Notify(ToastLevel.Info, "Recording started", $"{_session.Title}\nCapturing {string.Join(", ", what)}.");
        }
        catch (Exception ex)
        {
            Log.Write($"Start failed: {ex}");
            _session = null;
            Notify(ToastLevel.Error, "Recording could not start", ex.Message);
        }
        UpdateState();
    }

    void Stop()
    {
        var session = _session;
        if (session == null) return;
        _session = null;
        _tick.Stop();
        session.Stop();
        UpdateState(); // icon and menu back to "not recording" straight away
        var folder = session.Folder;
        var title = session.Title;

        // build now (Summary and/or Video), or leave the recording as it is and build later with (Re)Build
        var (choice, ticks) = ConfirmDialog.ChooseWith(
            $"Recording finished: {title}\n\nBuild it now, or leave the recording in its folder and build it later with (Re)Build?",
            [("Summary", _cfg.Last.Summary), ("Video", _cfg.Last.Video)], needsCheck: [0],
            "Build now", "Later");
        if (choice != 0)
        {
            Notify(ToastLevel.Success, "Recording saved", $"{title}\nThe recording is in {folder}. Build it any time with (Re)Build.", clickOpens: folder);
            return;
        }
        var o = Remember(ticks);
        Notify(ToastLevel.Info, "Recording stopped", $"Building {What(o)} for {title}. This can take a few minutes.");
        RunJob(title, $"Building {What(o)}...", "Building",
            progress => MeetingJob.Build(_cfg, folder, o, progress),
            failNote: $"The recording is kept in {folder}", failReveal: folder);
    }

    BuildOptions Remember(bool[] ticks)
    {
        var o = new BuildOptions(ticks[0], ticks[1]);
        _cfg.Last.Summary = o.Summary;
        _cfg.Last.Video = o.Video;
        _cfg.Save();
        return o;
    }

    static string What(BuildOptions o) => o.Summary && o.Video ? "summary and video" : o.Summary ? "summary" : "video";

    /// <summary>(Re)Build: Summary and/or Video, from a meeting folder or a ZIP file; validates first.</summary>
    void Rebuild()
    {
        if (_session != null || _processingCount > 0) return;
        var (pick, ticks) = ConfirmDialog.ChooseWith(
            "What should be built, and from a meeting folder or a ZIP file?",
            [("Summary", _cfg.Last.Summary), ("Video", _cfg.Last.Video)], needsCheck: [0, 1],
            "Meeting folder", "ZIP file", "Cancel");
        if (pick == 2) return;
        var o = Remember(ticks);
        var start = Directory.Exists(_cfg.OutputFolder) ? _cfg.OutputFolder : "";

        string? zip = null, folder = null, problem = null;
        if (pick == 0)
        {
            using var fb = new FolderBrowserDialog
            {
                Description = "Meeting folder to (re)build",
                UseDescriptionForTitle = true,
                SelectedPath = start,
                ShowNewFolderButton = false,
            };
            if (fb.ShowDialog() != DialogResult.OK) return;
            folder = fb.SelectedPath;
            var found = MeetingJob.Describe(folder);
            if (found == null) problem = "No MeetScope meeting was found in this folder.\nChoose the meeting's folder (for example 2026-11-30_173923) or its ZIP file.";
            else if (found != "recording") zip = found;
        }
        else
        {
            using var ofd = new OpenFileDialog
            {
                Title = "MeetScope meeting ZIP to (re)build",
                Filter = "MeetScope meeting (*.zip)|*.zip",
                InitialDirectory = start,
                CheckFileExists = true,
            };
            if (ofd.ShowDialog() != DialogResult.OK) return;
            zip = ofd.FileName;
            problem = ArchiveSeal.Validate(zip);
        }

        if (problem == null && zip != null)
        {
            if (!MeetingJob.IsWritable(zip)) problem = "The ZIP is in use by another program.";
            else if (o.Summary && !MeetingJob.IsWritable(MeetingJob.PdfFor(zip)))
                problem = $"Close {Path.GetFileName(MeetingJob.PdfFor(zip))} first; it is open in another program.";
            else if (o.Video && !MeetingJob.IsWritable(Path.ChangeExtension(zip, ".mp4")))
                problem = $"Close {Path.GetFileName(Path.ChangeExtension(zip, ".mp4"))} first; it is open in another program.";
        }
        if (problem != null)
        {
            MessageBox.Show(problem, "MeetScope - (Re)Build", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var name = zip != null ? Path.GetFileNameWithoutExtension(zip) : Path.GetFileName(folder!);
        Notify(ToastLevel.Info, "Build started", $"Building {What(o)} for {name}.");
        RunJob(name, $"Building {What(o)}...", "Building",
            progress => zip != null ? MeetingJob.BuildZip(_cfg, zip, o, progress) : MeetingJob.BuildFolder(_cfg, folder!, o, progress),
            failNote: "The original files were not changed.", failReveal: zip ?? folder!);
    }

    string _jobLabel = "Saving meeting";

    /// <summary>Runs a save / rebuild in the background with the hourglass dialog; one job at a time.</summary>
    void RunJob(string title, string heading, string label, Func<Action<string>, string> work, string failNote, string failReveal)
    {
        Interlocked.Increment(ref _processingCount);
        _jobLabel = label;
        UpdateState();
        var saving = _saving = new SavingDialog(title, heading);
        saving.Show();
        string? result = null;
        Task.Run(() =>
        {
            string? error = null;
            try
            {
                result = work(msg =>
                {
                    SetStatus(msg);
                    _ui.BeginInvoke(() => saving.SetStatus(msg));
                });
            }
            catch (Exception ex) { error = ex.Message; Log.Write($"{label} failed: {ex}"); }
            _ui.BeginInvoke(() =>
            {
                Interlocked.Decrement(ref _processingCount);
                _status = null;
                saving.Finish();
                saving.Dispose();
                _saving = null;
                if (error == null)
                    Notify(ToastLevel.Success, result != null && result.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "Video ready" : "Minutes ready",
                        $"{Path.GetFileName(result)}\nClick to show it.", clickOpens: result);
                else
                    Notify(ToastLevel.Error, label == "Building" ? "Build failed" : "Saving failed",
                        $"{error}\n{failNote}", clickOpens: failReveal);
                UpdateState();
            });
        });
    }

    string? _status;
    void SetStatus(string msg)
    {
        _status = msg;
        _ui.BeginInvoke(UpdateState);
    }

    void UpdateState()
    {
        if (_session != null)
        {
            var e = DateTime.Now - _session.StartedAt;
            _tray.Icon = _recording;
            _toggle.Text = "Stop recording";
            _toggle.Image = _stopImg;
            _toggle.Enabled = !_exiting;
            _rebuild.Enabled = false;
            SetTip($"MeetScope - recording {e:hh\\:mm\\:ss}, {_session.ScreenshotCount} screenshots");
        }
        else if (_processingCount > 0)
        {
            _tray.Icon = _processing;
            _toggle.Text = $"{_jobLabel}... (double-click icon to view)";
            _toggle.Image = _playImg;
            _toggle.Enabled = false;
            _rebuild.Enabled = false;
            SetTip("MeetScope - " + (_status ?? "processing..."));
        }
        else
        {
            _tray.Icon = _idle;
            _toggle.Text = "Start recording";
            _toggle.Image = _playImg;
            _toggle.Enabled = !_exiting;
            _rebuild.Enabled = !_exiting;
            SetTip("MeetScope - not recording");
        }
    }

    void SetTip(string text) => _tray.Text = text.Length > 127 ? text[..127] : text;

    /// <summary>Opens Explorer with the saved PDF selected (or the folder).</summary>
    static void Reveal(string? path)
    {
        if (path == null) return;
        string args = File.Exists(path) ? $"/select,\"{path}\"" : Directory.Exists(path) ? $"\"{path}\"" : "";
        if (args.Length > 0) System.Diagnostics.Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }

    void Exit()
    {
        // always confirm
        var question = _session != null
            ? "Recording is in progress. Stop it and exit?\nThe meeting will be saved before MeetScope closes."
            : _processingCount > 0
                ? $"{_jobLabel} is still running. Exit when it is done?"
                : "Exit MeetScope?";
        if (!ConfirmDialog.Ask(question, _session != null ? "Stop and exit" : "Exit")) return;
        if (_session != null) Stop();
        if (_processingCount > 0)
        {
            _exiting = true;
            _exit.Enabled = false;
            _toggle.Enabled = false;
            _rebuild.Enabled = false;
            SetTip("MeetScope - finishing report, will exit when done");
            Notify(ToastLevel.Info, "MeetScope will exit soon", $"{_jobLabel} is finishing first.");
            var wait = new System.Windows.Forms.Timer { Interval = 500 };
            wait.Tick += (_, _) => { if (_processingCount == 0) { wait.Stop(); Quit(); } };
            wait.Start();
            return;
        }
        Quit();
    }

    void Quit()
    {
        _tray.Visible = false;
        _tray.Dispose();
        ExitThread();
    }
}
