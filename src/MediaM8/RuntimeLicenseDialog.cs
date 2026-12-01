using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace MediaM8;

// Read-only access to the versioned texts embedded in the running executable.
// This is an information viewer, not a license acceptance dialog.
internal static class RuntimeLicenseDialog
{
    private static readonly string[] Files =
    [
        "README.txt",
        "NETCore-LICENSE.txt",
        "NETCore-THIRD-PARTY-NOTICES.txt",
        "WindowsDesktop-LICENSE.txt",
        "WinForms-THIRD-PARTY-NOTICES.txt"
    ];

    public static void Show(IWin32Window owner)
    {
        using var dialog = new Form
        {
            Text = "Bundled .NET licences",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = true,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(720, 510),
            MinimumSize = new Size(480, 340),
            Font = new Font("Segoe UI", 9f)
        };

        var selector = new ComboBox
        {
            Location = new Point(16, 16),
            Size = new Size(688, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Runtime licence or notice",
            TabIndex = 0
        };
        selector.Items.AddRange(Files);
        var content = new RichTextBox
        {
            Location = new Point(16, 56),
            Size = new Size(688, 398),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            ReadOnly = true,
            DetectUrls = false,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
            AccessibleName = "Licence or notice text",
            TabIndex = 1
        };
        var close = new Button
        {
            Text = "Close",
            Location = new Point(616, 466),
            Size = new Size(88, 30),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            DialogResult = DialogResult.OK,
            TabIndex = 2
        };

        selector.SelectedIndexChanged += (_, _) =>
        {
            if (selector.SelectedItem is not string file) return;
            try
            {
                using var stream = Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("MediaM8.RuntimeLicenses." + file)
                    ?? throw new InvalidDataException("Embedded licence file missing.");
                using var reader = new StreamReader(stream);
                content.Text = reader.ReadToEnd();
                content.SelectionStart = 0;
                content.SelectionLength = 0;
                content.ScrollToCaret();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                content.Text = "The embedded licence text could not be read. " +
                    "Please consult the licence information supplied with this release.";
            }
        };

        dialog.Controls.AddRange([selector, content, close]);
        selector.SelectedIndex = 0;
        dialog.CancelButton = close;
        ThemeManager.Apply(dialog);
        WindowLayout.Prepare(dialog);
        dialog.ShowDialog(owner);
    }
}
