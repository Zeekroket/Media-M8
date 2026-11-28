using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class AppMessageBox : Form
{
    private readonly MessageDialogPolicy _policy;
    private readonly Label _message = new();
    private readonly TextBox _scrollMessage = new();
    private readonly PictureBox _icon = new();
    private readonly Button _first = new();
    private readonly Button _second = new();
    private readonly Button _defaultButton;
    private readonly IWin32Window _owner;
    private readonly Bitmap _iconBitmap;

    private AppMessageBox(IWin32Window owner, string text, string caption,
        MessageDialogPolicy policy, Icon icon)
    {
        _owner = owner;
        _policy = policy;
        Text = caption;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(520, 180);
        Font = new Font("Segoe UI", 9f);

        _iconBitmap = icon.ToBitmap();
        _icon.Image = _iconBitmap;
        _icon.SizeMode = PictureBoxSizeMode.Zoom;
        _icon.SetBounds(20, 20, 32, 32);

        _message.Text = text;
        _message.UseMnemonic = false;
        _message.SetBounds(66, 20, 434, 100);
        _scrollMessage.Text = text;
        _scrollMessage.Multiline = true;
        _scrollMessage.ReadOnly = true;
        _scrollMessage.ScrollBars = ScrollBars.Vertical;
        _scrollMessage.WordWrap = true;
        _scrollMessage.AccessibleName = "Message";
        _scrollMessage.Visible = false;
        _scrollMessage.SetBounds(66, 20, 434, 100);

        ConfigureButton(_first, policy.First);
        _first.SetBounds(310, 135, 90, 32);
        _second.SetBounds(410, 135, 90, 32);
        if (policy.Second is { } second)
            ConfigureButton(_second, second);
        else
            _second.Visible = false;

        _first.TabIndex = 1;
        _second.TabIndex = 2;
        _defaultButton = policy.Default == policy.First ? _first : _second;
        AcceptButton = _defaultButton;
        if (policy.Dismiss is { } dismiss)
            CancelButton = dismiss == policy.First ? _first : _second;

        Controls.AddRange([_icon, _message, _scrollMessage, _first, _second]);
        WindowLayout.Prepare(this);
        Load += (_, _) => LayoutMessage();
        Shown += (_, _) => _defaultButton.Focus();
        ThemeManager.Apply(this);
    }

    public static DialogResult Show(IWin32Window owner, string text, string caption,
        MessageBoxButtons buttons, MessageBoxIcon icon,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        var choices = buttons switch
        {
            MessageBoxButtons.OK => MessageChoices.Ok,
            MessageBoxButtons.OKCancel => MessageChoices.OkCancel,
            MessageBoxButtons.YesNo => MessageChoices.YesNo,
            _ => throw new ArgumentOutOfRangeException(nameof(buttons))
        };
        var graphic = icon switch
        {
            MessageBoxIcon.Warning => SystemIcons.Warning,
            MessageBoxIcon.Error => SystemIcons.Error,
            MessageBoxIcon.Question => SystemIcons.Question,
            MessageBoxIcon.Information => SystemIcons.Information,
            _ => throw new ArgumentOutOfRangeException(nameof(icon))
        };

        using var dialog = new AppMessageBox(owner, text, caption,
            MessageDialogPolicy.Create(choices, defaultButton == MessageBoxDefaultButton.Button2), graphic);
        return dialog.ShowDialog(owner);
    }

    private static DialogResult ToResult(MessageChoice choice) => choice switch
    {
        MessageChoice.Ok => DialogResult.OK,
        MessageChoice.Cancel => DialogResult.Cancel,
        MessageChoice.Yes => DialogResult.Yes,
        MessageChoice.No => DialogResult.No,
        _ => throw new ArgumentOutOfRangeException(nameof(choice))
    };

    private static void ConfigureButton(Button button, MessageChoice choice)
    {
        button.Text = choice == MessageChoice.Ok ? "OK" : choice.ToString();
        button.DialogResult = ToResult(choice);
    }

    // Match native Yes/No boxes: Escape and the window close command cannot
    // silently select a response. OK and OK/Cancel retain their native dismissal.
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_policy is { Dismiss: null })
                cp.ClassStyle |= 0x0200; // CS_NOCLOSE
            return cp;
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape && _policy.Dismiss is null)
            return true;
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            if (_policy.Dismiss is null && DialogResult is not (DialogResult.Yes or DialogResult.No))
                e.Cancel = true;
            else if (_policy.Dismiss is { } dismiss && DialogResult is DialogResult.None or DialogResult.Cancel)
                DialogResult = ToResult(dismiss);
        }
        base.OnFormClosing(e);
    }

    private void LayoutMessage()
    {
        int P(int value) => WindowLayout.Pixels(this, value);
        var screen = Screen.FromHandle(_owner.Handle).WorkingArea;
        var borderWidth = Width - ClientSize.Width;
        var borderHeight = Height - ClientSize.Height;
        var pad = P(18);
        var gap = P(12);
        var iconSize = P(32);
        var buttonHeight = P(32);
        var buttonWidth = P(90);
        var width = Math.Min(P(520), Math.Max(1, screen.Width - borderWidth - P(12)));
        var textX = pad + iconSize + gap;
        var textWidth = Math.Max(1, width - textX - pad);
        var measured = TextRenderer.MeasureText(_message.Text, _message.Font,
            new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
        var maxBody = Math.Max(1, screen.Height - borderHeight - 3 * pad - buttonHeight - P(16));
        var bodyHeight = Math.Min(maxBody, Math.Max(iconSize, measured.Height + P(8)));
        var scroll = measured.Height + P(8) > maxBody;

        SuspendLayout();
        try
        {
            ClientSize = new Size(width, pad + bodyHeight + pad + buttonHeight + pad);
            _icon.SetBounds(pad, pad, iconSize, iconSize);
            _message.SetBounds(textX, pad, textWidth, bodyHeight);
            _scrollMessage.Bounds = _message.Bounds;
            _message.Visible = !scroll;
            _scrollMessage.Visible = scroll;
            var buttonY = pad + bodyHeight + pad;
            var available = Math.Max(1, width - 2 * pad);
            buttonWidth = Math.Min(buttonWidth, _policy.Second is null ? available : Math.Max(1, (available - gap) / 2));
            _first.SetBounds(width - pad - buttonWidth - (_policy.Second is null ? 0 : buttonWidth + gap),
                buttonY, buttonWidth, buttonHeight);
            _second.SetBounds(width - pad - buttonWidth, buttonY, buttonWidth, buttonHeight);
        }
        finally { ResumeLayout(true); }

        // Recenter after measuring long messages, without leaving the owner's monitor.
        var center = _owner is Control control
            ? control.RectangleToScreen(control.ClientRectangle)
            : screen;
        Location = new Point(
            Math.Clamp(center.Left + (center.Width - Width) / 2, screen.Left, Math.Max(screen.Left, screen.Right - Width)),
            Math.Clamp(center.Top + (center.Height - Height) / 2, screen.Top, Math.Max(screen.Top, screen.Bottom - Height)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Image = null;
            _iconBitmap?.Dispose();
        }
        base.Dispose(disposing);
    }
}
