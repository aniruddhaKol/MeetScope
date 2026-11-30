namespace MeetScope;

/// <summary>Small confirmation with a primary action button and a secondary Cancel (Cancel is the default).</summary>
sealed class ConfirmDialog : Form
{
    public ConfirmDialog(string message, string action)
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
        Padding = new Padding(14, 14, 14, 10);
        Font = SystemFonts.MessageBoxFont ?? Font;

        var icon = new PictureBox
        {
            Image = SystemIcons.Question.ToBitmap(),
            SizeMode = PictureBoxSizeMode.AutoSize,
            Margin = new Padding(0, 0, 12, 0),
        };
        var text = new Label { Text = message, AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 6, 0, 0) };

        var action1 = StartDialog.StyledButton(action, primary: true);
        action1.DialogResult = DialogResult.OK;
        var cancel = StartDialog.StyledButton("Cancel", primary: false);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        AcceptButton = cancel; // Enter does the safe thing

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill,
            Padding = new Padding(0, 14, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(action1);

        var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, MinimumSize = new Size(340, 0) };
        grid.Controls.Add(icon, 0, 0);
        grid.Controls.Add(text, 1, 0);
        grid.Controls.Add(buttons, 0, 1);
        grid.SetColumnSpan(buttons, 2);
        Controls.Add(grid);

        Shown += (_, _) => cancel.Focus();
    }

    public static bool Ask(string message, string action)
    {
        using var d = new ConfirmDialog(message, action);
        return d.ShowDialog() == DialogResult.OK;
    }
}
