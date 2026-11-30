using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MeetScope;

/// <summary>Shown after Stop while the meeting is processed: wooden hourglass + current step. Closing it only hides it.</summary>
sealed class SavingDialog : Form
{
    const int LoaderSize = 64;
    const int Pad = 24; // same space on every side; wide enough for the hourglass while it turns over
    int _insetX, _insetY;   // empty space left of / above the upright hourglass inside its frame
    readonly PictureBox _loader = new() { SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(0, 0, 14, 0) };
    readonly Label _status = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 4, 0, 0) };
    readonly System.Windows.Forms.Timer _timer = new();
    readonly List<Bitmap> _frames = [];
    int _frame;

    public SavingDialog(string title, string headingText = "Saving meeting...")
    {
        Text = "MeetScope";
        Icon = Assets.Icon("meetscope.ico", SystemInformation.SmallIconSize);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(Pad);
        Font = SystemFonts.MessageBoxFont ?? Font;

        LoadFrames();
        if (_frames.Count > 0) { _loader.Image = _frames[0]; _loader.Size = _frames[0].Size; }

        var heading = new Label { Text = headingText, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty };
        var name = new Label { Text = title, AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 0) };
        _status.Margin = new Padding(0, 4, 0, 0);
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left, Margin = Padding.Empty, Padding = Padding.Empty };
        text.Controls.AddRange([heading, name, _status]);

        _row = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, MinimumSize = new Size(360, 0),
            Location = new Point(Math.Max(0, Pad - _insetX), Math.Max(0, Pad - _insetY)), Margin = Padding.Empty, Padding = Padding.Empty,
        };
        _row.Controls.Add(_loader, 0, 0);
        _row.Controls.Add(text, 1, 0);
        Controls.Add(_row);
        _texts = [heading, name];
        Load += (_, _) => Align();

        _timer.Interval = 90; // GIF frame delay
        _timer.Tick += (_, _) =>
        {
            if (_frames.Count == 0) return;
            _frame = (_frame + 1) % _frames.Count;
            _loader.Image = _frames[_frame];
        };
        _timer.Start();

        // closing just hides; processing continues (tray icon stays amber)
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && !_done) { e.Cancel = true; Hide(); }
        };
    }

    bool _done;
    readonly TableLayoutPanel _row;
    Label[] _texts = [];

    /// <summary>
    /// Places the content so what is actually drawn (upright hourglass, text) has the same gap on all four sides.
    /// Measured from a rendering, so it holds at any display scale.
    /// </summary>
    void Align()
    {
        try
        {
            var shown = _loader.Image;
            if (_frames.Count > 0) _loader.Image = _frames[0];
            Padding = Padding.Empty;
            _row.Location = Point.Empty;
            PerformLayout();
            using var bmp = new Bitmap(_row.Width, _row.Height);
            using (var g = Graphics.FromImage(bmp)) g.Clear(BackColor);
            _row.DrawToBitmap(bmp, new Rectangle(Point.Empty, _row.Size));
            _loader.Image = shown;
            var ink = InkBounds(bmp, BackColor);
            if (ink.IsEmpty) { Padding = new Padding(Pad); _row.Location = new Point(Pad, Pad); return; }
            _row.Location = new Point(Math.Max(0, Pad - ink.Left), Math.Max(0, Pad - ink.Top));
            Padding = new Padding(0, 0, Math.Max(0, Pad - (_row.Width - ink.Right)), Math.Max(0, Pad - (_row.Height - ink.Bottom)));
        }
        catch (Exception ex) { Log.Write($"Saving dialog layout: {ex.Message}"); }
    }

    static Rectangle InkBounds(Bitmap b, Color bg)
    {
        int l = b.Width, t = b.Height, r = -1, btm = -1;
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[d.Stride * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
        b.UnlockBits(d);
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
            {
                int i = y * d.Stride + x * 4;
                if (Math.Abs(px[i] - bg.B) + Math.Abs(px[i + 1] - bg.G) + Math.Abs(px[i + 2] - bg.R) <= 40) continue;
                if (x < l) l = x; if (x > r) r = x;
                if (y < t) t = y; if (y > btm) btm = y;
            }
        return r < 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r + 1, btm + 1);
    }

    public void SetStatus(string text)
    {
        if (IsDisposed) return;
        _status.Text = char.ToUpper(text[0]) + text[1..];
        // keep the gaps equal if the status line becomes the widest text
        if (_status.PreferredWidth > _texts.DefaultIfEmpty().Max(l => l?.PreferredWidth ?? 0)) Align();
    }

    public void Finish()
    {
        _done = true;
        _timer.Stop();
        Close();
    }

    /// <summary>
    /// Pre-scales the GIF frames with high quality (like PriKosh's busy overlay), cropped to the area the
    /// hourglass actually uses so its visible edge lines up with the dialog padding.
    /// </summary>
    void LoadFrames()
    {
        try
        {
            using var s = Assets.Open("hourglass.gif");
            using var anim = Image.FromStream(s);
            var dim = new FrameDimension(anim.FrameDimensionsList[0]);
            int count = anim.GetFrameCount(dim);

            // union of the visible pixels over all frames
            var raw = new List<Bitmap>();
            var bounds = new List<Rectangle>();
            Rectangle box = Rectangle.Empty;
            for (int i = 0; i < count; i++)
            {
                anim.SelectActiveFrame(dim, i);
                var f = new Bitmap(anim);
                raw.Add(f);
                var b = VisibleBounds(f);
                bounds.Add(b);
                box = box.IsEmpty ? b : Rectangle.Union(box, b);
            }
            if (box.IsEmpty) box = new Rectangle(0, 0, anim.Width, anim.Height);
            // the pose shown most of the time (upright hourglass)
            var upright = bounds.Where(b => !b.IsEmpty).GroupBy(b => (b.Left, b.Top)).OrderByDescending(g => g.Count()).First().First();

            int h = (int)Math.Round(LoaderSize * Assets.DpiScale());
            int w = (int)Math.Round(h * (double)box.Width / box.Height);
            double k = (double)h / box.Height;
            _insetX = (int)Math.Round((upright.Left - box.Left) * k);
            _insetY = (int)Math.Round((upright.Top - box.Top) * k);
            foreach (var f in raw)
            {
                var o = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(o))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(f, new Rectangle(0, 0, w, h), box, GraphicsUnit.Pixel);
                }
                _frames.Add(o);
                f.Dispose();
            }
        }
        catch (Exception ex) { Log.Write($"Hourglass: {ex.Message}"); }
    }

    static Rectangle VisibleBounds(Bitmap b)
    {
        int l = b.Width, t = b.Height, r = -1, btm = -1;
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var px = new byte[d.Stride * b.Height];
        System.Runtime.InteropServices.Marshal.Copy(d.Scan0, px, 0, px.Length);
        b.UnlockBits(d);
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                if (px[y * d.Stride + x * 4 + 3] > 16)
                {
                    if (x < l) l = x; if (x > r) r = x;
                    if (y < t) t = y; if (y > btm) btm = y;
                }
        return r < 0 ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r + 1, btm + 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            foreach (var f in _frames) f.Dispose();
        }
        base.Dispose(disposing);
    }
}
