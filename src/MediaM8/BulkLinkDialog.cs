using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class BulkLinkDialog : Form
{
    private readonly TextBox _links = new();
    public BulkLinkInput Input { get; private set; } = BulkLinkQueue.Parse(string.Empty);

    public BulkLinkDialog(DownloadRequest settings)
    {
        Text = "Add multiple links";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(600, 465);
        Font = new Font("Segoe UI", 9f);

        var settingsLabel = new Label
        {
            Text = "Download settings for every link",
            Bounds = new Rectangle(20, 15, 560, 22)
        };
        var settingsBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Bounds = new Rectangle(20, 40, 560, 100),
            AccessibleName = "Batch download settings",
            TabIndex = 0,
            Text = $"{(settings.DownloadAsMp3 ? "MP3" : "Video")} · {(settings.DownloadAsMp3 ? settings.AudioQuality : settings.VideoQuality)}" +
                Environment.NewLine + "Save to: " + settings.Folder +
                Environment.NewLine + $"Playlist: {(settings.DownloadPlaylist ? "Yes" : "No")} · Skip previously downloaded: {(settings.SkipPreviouslyDownloaded ? "Yes" : "No")}" +
                Environment.NewLine + $"Open folder when finished: {(settings.OpenFolderWhenFinished ? "Yes" : "No")}"
        };

        var label = new Label
        {
            Text = "Paste or type one HTTP or HTTPS &link per line.",
            Bounds = new Rectangle(20, 152, 560, 24),
            TabIndex = 1
        };
        _links.SetBounds(20, 180, 560, 190);
        _links.Multiline = true;
        _links.ScrollBars = ScrollBars.Both;
        _links.WordWrap = false;
        _links.AcceptsReturn = true;
        _links.MaxLength = 0;
        _links.AccessibleName = "Links, one per line";
        _links.TabIndex = 2;

        var validation = new TextBox
        {
            Bounds = new Rectangle(20, 377, 560, 42),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Link validation",
            TabIndex = 3
        };
        var add = new Button
        {
            Text = "Add to queue",
            Bounds = new Rectangle(355, 422, 130, 32),
            Enabled = false,
            TabIndex = 4
        };
        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Bounds = new Rectangle(495, 422, 85, 32),
            TabIndex = 5
        };

        void RefreshValidation()
        {
            Input = BulkLinkQueue.Parse(_links.Text);
            add.Enabled = Input.CanAdd;
            if (Input.InvalidLines.Count > 0)
            {
                var lines = string.Join(", ", Input.InvalidLines);
                validation.Text = $"{Input.InvalidLines.Count} invalid line(s). Correct these before adding. {Input.Links.Count} valid link(s).\r\nLines: {lines}.";
            }
            else
                validation.Text = Input.Links.Count == 0
                    ? "Enter at least one link. Empty lines are ignored."
                    : $"{Input.Links.Count} valid link(s). Website support is checked during download.";
        }

        _links.TextChanged += (_, _) => RefreshValidation();
        add.Click += (_, _) =>
        {
            RefreshValidation();
            if (!Input.CanAdd)
                return;
            DialogResult = DialogResult.OK;
            Close();
        };
        Controls.AddRange([settingsLabel, settingsBox, label, _links, validation, add, cancel]);
        // Enter remains a newline in the link editor. The Add button is explicit.
        CancelButton = cancel;
        WindowLayout.Prepare(this);
        ThemeManager.Apply(this);
        RefreshValidation();
        Shown += (_, _) => _links.Focus();
    }
}
