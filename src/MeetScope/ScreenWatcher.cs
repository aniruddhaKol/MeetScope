using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace MeetScope;

/// <summary>
/// Samples the screen (or one window) and saves a screenshot only when the content changed noticeably
/// and then stayed still. Grid cells that keep changing (webcam tiles, playing video) are ignored.
/// </summary>
sealed class ScreenWatcher
{
    const int SmallW = 256;
    const int GridX = 16, GridY = 9;
    const int HistoryTicks = 20;
    const int RecentHashes = 8;

    readonly CaptureConfig _cfg;
    readonly StartOptions _opt;
    readonly string _folder, _shotsDir, _debugDir;
    readonly Stopwatch _clock;
    readonly Action<ScreenshotInfo> _onSaved;
    /// <summary>(isWarning, message): captured window gone / back.</summary>
    public Action<bool, string>? Notice { get; set; }
    double _noFrameSince = -1;
    bool _noFrameWarned;
    readonly bool _debug;
    readonly CancellationTokenSource _cts = new();
    Thread? _thread;

    int _smallH;
    byte[]? _prev, _lastSaved;
    readonly Queue<ulong> _hashes = new();
    bool[,] _history = new bool[0, 0];
    int _historyPos, _historyCount;
    double _stableSince;
    bool _evaluated;
    StreamWriter? _csv;

    public ScreenWatcher(CaptureConfig cfg, StartOptions opt, string folder, Stopwatch clock, bool debug, Action<ScreenshotInfo> onSaved)
    {
        _cfg = cfg; _opt = opt; _folder = folder; _clock = clock; _debug = debug; _onSaved = onSaved;
        _shotsDir = Path.Combine(folder, "screenshots");
        _debugDir = Path.Combine(folder, "data", "debug");
        Directory.CreateDirectory(_shotsDir);
        if (debug) Directory.CreateDirectory(_debugDir);
    }

    public void Start()
    {
        if (_debug)
        {
            _csv = new StreamWriter(Path.Combine(_debugDir, "frames.csv")) { AutoFlush = true };
            _csv.WriteLine("# " + AppInfo.Line);
            _csv.WriteLine("t,changedVsPrev,busyCells,stableFor,decision");
        }
        _thread = new Thread(Loop) { IsBackground = true, Name = "ScreenWatcher", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public void Stop()
    {
        _cts.Cancel();
        _thread?.Join(5000);
        _csv?.Dispose();
    }

    void Loop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            var started = _clock.Elapsed.TotalMilliseconds;
            try { Tick(); }
            catch (Exception ex) { Log.Write($"Capture tick failed: {ex.Message}"); }
            var wait = _cfg.SampleIntervalMs - (int)(_clock.Elapsed.TotalMilliseconds - started);
            if (wait > 0) token.WaitHandle.WaitOne(wait);
        }
    }

    void Tick()
    {
        double t = _clock.Elapsed.TotalSeconds;
        using var full = Capture();
        if (full == null)
        {
            Csv(t, 0, 0, 0, "no-frame");
            if (_noFrameSince < 0) _noFrameSince = t;
            if (!_noFrameWarned && t - _noFrameSince > 5)
            {
                _noFrameWarned = true;
                Notice?.Invoke(true, "The captured window is closed or minimised. Screenshots are paused; audio is still recording.");
            }
            return;
        }
        if (_noFrameWarned) Notice?.Invoke(false, "The captured window is back. Screenshots resumed.");
        _noFrameSince = -1;
        _noFrameWarned = false;

        if (_smallH == 0 || _prev == null)
        {
            _smallH = Math.Max(GridY, (int)Math.Round(SmallW * (double)full.Height / full.Width));
            _history = new bool[HistoryTicks, GridX * GridY];
        }
        var cur = Downscale(full, SmallW, _smallH);
        if (_prev == null || _prev.Length != cur.Length)
        {
            _prev = cur;
            _stableSince = t;
            _evaluated = false;
            return;
        }

        // per-cell change against previous sample
        var cellChanged = CellChanges(_prev, cur, out double changedVsPrev);
        PushHistory(cellChanged);
        var busy = BusyCells();
        int busyCount = busy.Count(b => b);

        // stable = no non-busy cell changed
        bool stable = true;
        for (int i = 0; i < cellChanged.Length; i++)
            if (cellChanged[i] && !busy[i]) { stable = false; break; }

        _prev = cur;
        if (!stable)
        {
            _stableSince = t;
            _evaluated = false;
            Csv(t, changedVsPrev, busyCount, 0, "changing");
            return;
        }

        double stableFor = t - _stableSince;
        if (_evaluated || stableFor < _cfg.StableSeconds)
        {
            Csv(t, changedVsPrev, busyCount, stableFor, "stable");
            return;
        }
        _evaluated = true;

        string decision = Evaluate(cur, busy, busyCount, out var reject);
        Csv(t, changedVsPrev, busyCount, stableFor, decision);
        if (decision == "saved") Save(full, cur, busy, t);
        else if (_debug && reject) SaveDebug(full, decision, t);
    }

    string Evaluate(byte[] cur, bool[] busy, int busyCount, out bool reject)
    {
        reject = true;
        if (busyCount > busy.Length * 0.8) return "reject-mostly-moving";
        if (StdDev(cur) < 6) return "reject-blank";
        if (_lastSaved != null)
        {
            double diff = MaskedDiff(_lastSaved, cur, busy);
            if (diff < _cfg.MinChangeFraction) { reject = false; return "same-as-last"; }
        }
        ulong h = DHash(cur, busy);
        foreach (var old in _hashes)
            if ((int)ulong.PopCount(old ^ h) <= _cfg.DuplicateHashDistance) return "reject-duplicate";
        return "saved";
    }

    void Save(Bitmap full, byte[] cur, bool[] busy, double t)
    {
        _lastSaved = cur;
        _hashes.Enqueue(DHash(cur, busy));
        while (_hashes.Count > RecentHashes) _hashes.Dequeue();

        var name = Offset(t).Replace(":", "") + ".png";
        var path = Path.Combine(_shotsDir, name);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(_shotsDir, $"{Offset(t).Replace(":", "")}_{n}.png");
        using var img = Fit(full, _cfg.MaxImageWidth);
        img.Save(path, ImageFormat.Png);
        PngMeta.Stamp(path);
        _onSaved(new ScreenshotInfo
        {
            T = Math.Round(t, 2),
            File = "screenshots/" + Path.GetFileName(path),
            Width = img.Width,
            Height = img.Height,
        });
    }

    void SaveDebug(Bitmap full, string reason, double t)
    {
        try
        {
            using var img = Fit(full, 960);
            var dbg = Path.Combine(_debugDir, $"{reason}_{Offset(t).Replace(":", "")}.png");
            img.Save(dbg, ImageFormat.Png);
            PngMeta.Stamp(dbg);
        }
        catch (Exception ex) { Log.Write($"Debug save failed: {ex.Message}"); }
    }

    void Csv(double t, double changed, int busy, double stableFor, string decision) =>
        _csv?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{t:F2},{changed:F4},{busy},{stableFor:F1},{decision}"));

    public static string Offset(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
    }

    // ---------- capture ----------

    Bitmap? Capture()
    {
        if (_opt.CaptureWindow)
        {
            var h = _opt.WindowHandle;
            if (!Native.IsWindow(h) || Native.IsIconic(h)) return null;
            var r = Native.GetBounds(h);
            Native.GetWindowRect(h, out var wr);
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            if (ww < 50 || wh < 50) return null;
            var whole = new Bitmap(ww, wh, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(whole))
            {
                var hdc = g.GetHdc();
                try { Native.PrintWindow(h, hdc, Native.PW_RENDERFULLCONTENT); }
                finally { g.ReleaseHdc(hdc); }
            }
            // crop invisible DWM borders
            var crop = new Rectangle(r.Left - wr.Left, r.Top - wr.Top, r.Width, r.Height);
            crop.Intersect(new Rectangle(0, 0, ww, wh));
            if (crop.Width < 50 || crop.Height < 50 || crop.Size == whole.Size) return whole;
            var cropped = whole.Clone(crop, PixelFormat.Format32bppArgb);
            whole.Dispose();
            return cropped;
        }
        var b = (_opt.Monitor ?? Screen.PrimaryScreen!).Bounds;
        var bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(b.Location, Point.Empty, b.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    static Bitmap Fit(Bitmap src, int maxWidth)
    {
        if (src.Width <= maxWidth) return new Bitmap(src);
        int h = (int)Math.Round(src.Height * (double)maxWidth / src.Width);
        var dst = new Bitmap(maxWidth, h, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, 0, 0, maxWidth, h);
        return dst;
    }

    static byte[] Downscale(Bitmap src, int w, int h)
    {
        using var small = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(src, 0, 0, w, h);
        }
        var data = small.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var raw = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, raw, 0, raw.Length);
        small.UnlockBits(data);
        var gray = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * data.Stride + x * 4;
                gray[y * w + x] = (byte)((raw[i] * 29 + raw[i + 1] * 150 + raw[i + 2] * 77) >> 8);
            }
        return gray;
    }

    // ---------- analysis ----------

    int Cell(int x, int y) => Math.Min(GridY - 1, y * GridY / _smallH) * GridX + Math.Min(GridX - 1, x * GridX / SmallW);

    bool[] CellChanges(byte[] a, byte[] b, out double changedFraction)
    {
        var counts = new int[GridX * GridY];
        var totals = new int[GridX * GridY];
        int changed = 0;
        for (int y = 0; y < _smallH; y++)
            for (int x = 0; x < SmallW; x++)
            {
                int i = y * SmallW + x, c = Cell(x, y);
                totals[c]++;
                if (Math.Abs(a[i] - b[i]) > _cfg.PixelThreshold) { counts[c]++; changed++; }
            }
        changedFraction = changed / (double)a.Length;
        var res = new bool[counts.Length];
        for (int c = 0; c < counts.Length; c++) res[c] = counts[c] >= Math.Max(2, totals[c] / 100);
        return res;
    }

    void PushHistory(bool[] cellChanged)
    {
        for (int c = 0; c < cellChanged.Length; c++) _history[_historyPos, c] = cellChanged[c];
        _historyPos = (_historyPos + 1) % HistoryTicks;
        _historyCount = Math.Min(HistoryTicks, _historyCount + 1);
    }

    bool[] BusyCells()
    {
        var busy = new bool[GridX * GridY];
        if (_historyCount < 6) return busy;
        for (int c = 0; c < busy.Length; c++)
        {
            int n = 0;
            for (int k = 0; k < _historyCount; k++) if (_history[k, c]) n++;
            busy[c] = n > _historyCount * _cfg.BusyCellFraction;
        }
        return busy;
    }

    double MaskedDiff(byte[] a, byte[] b, bool[] busy)
    {
        int changed = 0, total = 0;
        for (int y = 0; y < _smallH; y++)
            for (int x = 0; x < SmallW; x++)
            {
                if (busy[Cell(x, y)]) continue;
                int i = y * SmallW + x;
                total++;
                if (Math.Abs(a[i] - b[i]) > _cfg.PixelThreshold) changed++;
            }
        return total == 0 ? 0 : changed / (double)total;
    }

    /// <summary>64-bit difference hash; busy (moving) cells are flattened so they don't affect it.</summary>
    ulong DHash(byte[] g, bool[] busy)
    {
        const int hw = 9, hh = 8;
        var v = new double[hw * hh];
        var n = new int[hw * hh];
        for (int y = 0; y < _smallH; y++)
            for (int x = 0; x < SmallW; x++)
            {
                int k = (y * hh / _smallH) * hw + x * hw / SmallW;
                v[k] += busy[Cell(x, y)] ? 128 : g[y * SmallW + x];
                n[k]++;
            }
        ulong h = 0;
        int bit = 0;
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw - 1; x++, bit++)
            {
                int k = y * hw + x;
                if (v[k] / Math.Max(1, n[k]) > v[k + 1] / Math.Max(1, n[k + 1])) h |= 1UL << bit;
            }
        return h;
    }

    static double StdDev(byte[] g)
    {
        double sum = 0, sq = 0;
        foreach (var p in g) { sum += p; sq += p * p; }
        double mean = sum / g.Length;
        return Math.Sqrt(Math.Max(0, sq / g.Length - mean * mean));
    }
}
