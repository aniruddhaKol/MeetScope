namespace MeetScope;

/// <summary>
/// Small question dialog: the first button is primary (filled), the others secondary (outlined).
/// The last button is the safe choice: it is the default, and Esc / closing the window picks it.
/// Optional checkboxes appear under the message; buttons listed in <c>needsCheck</c> are enabled only while at least one is ticked.
/// </summary>
sealed class ConfirmDialog : Form
{
    public int Choice { get; private set; }
    public bool[] Checked { get; }

    ConfirmDialog(string message, string[] buttons, (string Label, bool Value)[]? checks, int[]? needsCheck)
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
        checks ??= [];
        Checked = checks.Select(c => c.Value).ToArray();

        var icon = new PictureBox
        {
            Image = SystemIcons.Question.ToBitmap(),
            SizeMode = PictureBoxSizeMode.AutoSize,
            Margin = new Padding(0, 0, 12, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
        };
        var text = new Label { Text = message, AutoSize = true, MaximumSize = new Size(400, 0), Margin = Padding.Empty, Padding = Padding.Empty };

        // message + checkboxes form one block next to the icon
        var block = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false,
            Margin = Padding.Empty, Padding = Padding.Empty, Anchor = AnchorStyles.Top | AnchorStyles.Left,
        };
        block.Controls.Add(text);
        var buttonCtl = new Button[buttons.Length];
        var boxes = new List<CheckBox>();
        var boxRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false,
            Margin = new Padding(0, 10, 0, 0), Padding = Padding.Empty,
        };
        for (int i = 0; i < checks.Length; i++)
        {
            int index = i;
            var cb = new CheckBox { Text = checks[i].Label, Checked = checks[i].Value, AutoSize = true, Margin = new Padding(0, 0, 24, 0) };
            cb.CheckedChanged += (_, _) => { Checked[index] = cb.Checked; SyncButtons(); };
            boxes.Add(cb);
            boxRow.Controls.Add(cb);
        }
        if (checks.Length > 0) block.Controls.Add(boxRow);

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
            buttonCtl[i] = b;
            if (i == buttons.Length - 1) safe = b;
        }
        AcceptButton = safe;
        CancelButton = safe;

        void SyncButtons()
        {
            bool any = Checked.Length == 0 || Checked.Any(c => c);
            foreach (var i in needsCheck ?? [])
            {
                var b = buttonCtl[i];
                b.Enabled = any;
                if (i == 0) // primary button: show disabled clearly
                {
                    b.BackColor = any ? Color.FromArgb(30, 58, 110) : Color.FromArgb(168, 178, 194);
                    b.FlatAppearance.BorderColor = b.BackColor;
                }
            }
        }
        SyncButtons();

        var grid = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, MinimumSize = new Size(340, 0),
            Location = new Point(Pad, Pad), Margin = Padding.Empty, Padding = Padding.Empty,
        };
        grid.Controls.Add(icon, 0, 0);
        grid.Controls.Add(block, 1, 0);
        grid.Controls.Add(row, 0, 1);
        grid.SetColumnSpan(row, 2);
        Controls.Add(grid);

        Load += (_, _) =>
        {
            Ink.AlignTops(grid, icon, block, BackColor);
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
        using var d = new ConfirmDialog(message, buttons, null, null);
        d.ShowDialog();
        return d.Choice;
    }

    /// <summary>Question with checkboxes; buttons in <paramref name="needsCheck"/> need at least one ticked box.</summary>
    public static (int Choice, bool[] Checked) ChooseWith(string message, (string Label, bool Value)[] checks, int[] needsCheck, params string[] buttons)
    {
        using var d = new ConfirmDialog(message, buttons, checks, needsCheck);
        d.ShowDialog();
        return (d.Choice, d.Checked);
    }

    /// <summary>Primary action + Cancel; true when the action was chosen.</summary>
    public static bool Ask(string message, string action) => Choose(message, action, "Cancel") == 0;
}
