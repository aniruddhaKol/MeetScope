using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace MeetScope;

/// <summary>Shown after Stop while the meeting is processed: wooden hourglass + current step. Closing it only hides it.</summary>
sealed class SavingDialog : Form
{
    const int LoaderSize = 64;
    readonly PictureBox _loader = new() { SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(6, 6, 14, 6) };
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
        Padding = new Padding(12);
        Font = SystemFonts.MessageBoxFont ?? Font;

        LoadFrames();
        int px = (int)Math.Round(LoaderSize * Assets.DpiScale());
        _loader.Size = new Size(px, px);
        if (_frames.Count > 0) _loader.Image = _frames[0];

        var heading = new Label { Text = headingText, AutoSize = true, Font = new Font(Font, FontStyle.Bold) };
        var name = new Label { Text = title, AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 0) };
        var text = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Left };
        text.Controls.AddRange([heading, name, _status]);

        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, MinimumSize = new Size(360, 0) };
        row.Controls.Add(_loader, 0, 0);
        row.Controls.Add(text, 1, 0);
        Controls.Add(row);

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

    public void SetStatus(string text)
    {
        if (IsDisposed) return;
        _status.Text = char.ToUpper(text[0]) + text[1..];
    }

    public void Finish()
    {
        _done = true;
        _timer.Stop();
        Close();
    }

    /// <summary>Pre-scales the GIF frames with high quality (like PriKosh's busy overlay).</summary>
    void LoadFrames()
    {
        try
        {
            using var s = Assets.Open("hourglass.gif");
            using var anim = Image.FromStream(s);
            var dim = new FrameDimension(anim.FrameDimensionsList[0]);
            int count = anim.GetFrameCount(dim);
            int px = (int)Math.Round(LoaderSize * Assets.DpiScale());
            for (int i = 0; i < count; i++)
            {
                anim.SelectActiveFrame(dim, i);
                var f = new Bitmap(px, px, PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(f);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(anim, 0, 0, px, px);
                _frames.Add(f);
            }
        }
        catch (Exception ex) { Log.Write($"Hourglass: {ex.Message}"); }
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
