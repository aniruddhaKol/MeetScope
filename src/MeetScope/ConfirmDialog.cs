namespace MeetScope;

/// <summary>
/// Small question dialog: the first button is primary (filled), the others secondary (outlined).
/// The last button is the safe choice: it is the default, and Esc / closing the window picks it.
/// </summary>
sealed class ConfirmDialog : Form
{
    public int Choice { get; private set; }

    ConfirmDialog(string message, string[] buttons)
    {
        Text = "MeetScope";
        Icon = Assets.Icon("meetscope.ico", SystemInformation.SmallIconSize);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        const int Pad = 16; // same space on every side of the content
        Padding = new Padding(Pad);
        Font = SystemFonts.MessageBoxFont ?? Font;
        Choice = buttons.Length - 1;

        var icon = new PictureBox
        {
            Image = SystemIcons.Question.ToBitmap(),
            SizeMode = PictureBoxSizeMode.AutoSize,
            Margin = new Padding(0, 0, 12, 0),
        };
        var text = new Label { Text = message, AutoSize = true, MaximumSize = new Size(400, 0), Margin = Padding.Empty, Padding = Padding.Empty, Anchor = AnchorStyles.Top | AnchorStyles.Left };
        icon.Anchor = AnchorStyles.Top | AnchorStyles.Left;

        var row = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill,
            Padding = new Padding(0, 14, 0, 0), Margin = Padding.Empty,
        };
        Button? safe = null;
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            int index = i;
            var b = StartDialog.StyledButton(buttons[i], primary: i == 0);
            b.Margin = new Padding(8, 0, 0, 0);
            b.Click += (_, _) => { Choice = index; DialogResult = DialogResult.OK; };
            row.Controls.Add(b);
            if (i == buttons.Length - 1) safe = b;
        }
        AcceptButton = safe;
        CancelButton = safe;

        var grid = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, MinimumSize = new Size(340, 0),
            Location = new Point(Pad, Pad), Margin = Padding.Empty, Padding = Padding.Empty,
        };
        grid.Controls.Add(icon, 0, 0);
        grid.Controls.Add(text, 1, 0);
        grid.Controls.Add(row, 0, 1);
        grid.SetColumnSpan(row, 2);
        Controls.Add(grid);

        Load += (_, _) =>
        {
            Ink.AlignTops(grid, icon, text, BackColor);
            // keep the visible top edge exactly Pad from the window edge
            using var bmp = Ink.Render(grid, BackColor);
            var ink = Ink.Bounds(bmp, BackColor);
            if (!ink.IsEmpty) grid.Top = Math.Max(0, Pad - ink.Top);
        };
        Shown += (_, _) => safe?.Focus();
    }

    /// <summary>Index of the chosen button; the last (safe) one when closed.</summary>
    public static int Choose(string message, params string[] buttons)
    {
        using var d = new ConfirmDialog(message, buttons);
        d.ShowDialog();
        return d.Choice;
    }

    /// <summary>Primary action + Cancel; true when the action was chosen.</summary>
    public static bool Ask(string message, string action) => Choose(message, action, "Cancel") == 0;
}
