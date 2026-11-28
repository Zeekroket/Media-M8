using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class SavePresetDialog : Form
{
    private readonly TextBox _name = new();

    public string PresetName => _name.Text.Trim();

    public SavePresetDialog(bool downloadAsMp3, string quality)
    {
        Text = "Save current preset";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(400, 170);
        Font = new Font("Segoe UI", 9f);

        var selection = new Label
        {
            Text = $"{(downloadAsMp3 ? "MP3" : "Video")} · {quality}",
            AutoEllipsis = true,
            Bounds = new Rectangle(20, 17, 360, 24)
        };
        var label = new Label
        {
            Text = "&Name",
            Bounds = new Rectangle(20, 48, 360, 20)
        };
        _name.SetBounds(20, 72, 360, 25);
        _name.MaxLength = 80;
        _name.AccessibleName = "Preset name";
        _name.TabIndex = 1;
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK, Enabled = false };
        save.SetBounds(200, 118, 85, 32);
        save.TabIndex = 2;
        _name.TextChanged += (_, _) => save.Enabled = PresetName.Length > 0;
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        cancel.SetBounds(295, 118, 85, 32);
        cancel.TabIndex = 3;
        Controls.AddRange([selection, label, _name, save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;
        WindowLayout.Prepare(this);
        ThemeManager.Apply(this);
        Shown += (_, _) => _name.Focus();
    }
}
