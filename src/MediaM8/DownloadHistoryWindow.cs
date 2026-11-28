using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class DownloadHistoryWindow : Form
{
    private readonly DownloadHistoryStore _store;
    private readonly ListView _items = new();
    private readonly TextBox _details = new();
    private readonly Label _status = new();
    private readonly Button _openFolder = new();
    private readonly Button _clear = new();

    public DownloadHistoryWindow(DownloadHistoryStore store)
    {
        _store = store;
        Text = "Media M8 Download History";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 460);
        MinimumSize = new Size(640, 400);
        Font = new Font("Segoe UI", 9f);

        _items.SetBounds(20, 20, 720, 205);
        _items.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _items.View = View.Details;
        _items.FullRowSelect = true;
        _items.MultiSelect = false;
        _items.HideSelection = false;
        _items.AccessibleName = "Download history";
        _items.Columns.Add("Date", 145);
        _items.Columns.Add("Outcome", 100);
        _items.Columns.Add("Item", 450);
        _items.SelectedIndexChanged += (_, _) => ShowSelection();
        Controls.Add(_items);

        _details.SetBounds(20, 237, 720, 128);
        _details.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _details.Multiline = true;
        _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Vertical;
        _details.AccessibleName = "Selected download details";
        Controls.Add(_details);

        _status.SetBounds(20, 375, 720, 24);
        _status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _status.AutoEllipsis = true;
        Controls.Add(_status);

        _openFolder.Text = "Open folder";
        _openFolder.SetBounds(20, 413, 115, 32);
        _openFolder.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _openFolder.Click += (_, _) => OpenSelectedFolder();
        Controls.Add(_openFolder);

        _clear.Text = "Clear history";
        _clear.SetBounds(145, 413, 115, 32);
        _clear.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _clear.Click += (_, _) => ClearHistory();
        Controls.Add(_clear);

        var refresh = new Button { Text = "Refresh" };
        refresh.SetBounds(270, 413, 90, 32);
        refresh.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        refresh.Click += (_, _) => RefreshHistory();
        Controls.Add(refresh);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
        close.SetBounds(650, 413, 90, 32);
        close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        close.Click += (_, _) => Close();
        Controls.Add(close);
        CancelButton = close;

        WindowLayout.Prepare(this);
        Load += (_, _) =>
        {
            _items.Columns[0].Width = WindowLayout.Pixels(this, 145);
            _items.Columns[1].Width = WindowLayout.Pixels(this, 100);
            _items.Columns[2].Width = WindowLayout.Pixels(this, 450);
        };
        ThemeManager.ThemeChanged += ThemeChanged;
        FormClosed += (_, _) => ThemeManager.ThemeChanged -= ThemeChanged;
        ThemeManager.Apply(this);
        RefreshHistory();
    }

    private void ThemeChanged(object? sender, EventArgs e) => ThemeManager.Apply(this);

    private DownloadHistoryEntry? Selected =>
        _items.SelectedItems.Count == 1 ? _items.SelectedItems[0].Tag as DownloadHistoryEntry : null;

    public void RefreshHistory()
    {
        var selected = Selected;
        var error = _store.Read(out var entries);
        _items.BeginUpdate();
        try
        {
            _items.Items.Clear();
            foreach (var entry in entries.Reverse())
            {
                var row = new ListViewItem(entry.RecordedAtUtc.ToLocalTime().ToString("g")) { Tag = entry };
                row.SubItems.Add(FormatState(entry.State));
                row.SubItems.Add(entry.Request.DisplayName);
                _items.Items.Add(row);
                if (entry == selected)
                    row.Selected = true;
            }
        }
        finally { _items.EndUpdate(); }

        _clear.Enabled = error is null && entries.Length > 0;
        _status.Text = error is null ? $"{entries.Length} recorded download requests." : "History unavailable. See details.";
        ShowSelection();
        if (error is not null)
            _details.Text = error;
    }

    private static string FormatState(DownloadQueueState state) =>
        state == DownloadQueueState.CompletedWithSkips ? "With skips" : state.ToString();

    private void ShowSelection()
    {
        var entry = Selected;
        _openFolder.Enabled = entry is not null;
        if (entry is null)
        {
            _details.Clear();
            return;
        }

        var request = entry.Request;
        var format = request.DownloadAsMp3 ? "MP3" : "Video";
        var quality = request.DownloadAsMp3 ? request.AudioQuality : request.VideoQuality;
        _details.Text = $"Date: {entry.RecordedAtUtc.ToLocalTime():G}\r\n" +
            $"Outcome: {FormatState(entry.State)} — {entry.Detail}\r\n" +
            $"Title: {request.DisplayName}\r\nLink: {request.Url}\r\n" +
            $"Format: {format} · {quality}\r\nDestination: {request.Folder}\r\n" +
            $"Playlist: {(request.DownloadPlaylist ? "Yes" : "No")} · Archive: {(request.SkipPreviouslyDownloaded ? "Yes" : "No")} · Open when finished: {(request.OpenFolderWhenFinished ? "Yes" : "No")}\r\n" +
            "Recorded outcome only; output files have not been verified.";
    }

    private void OpenSelectedFolder()
    {
        if (Selected is not { } entry) return;
        try
        {
            var folder = entry.Request.Folder;
            if (!Directory.Exists(folder))
            {
                AppMessageBox.Show(this, "The recorded destination is not available.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Process.Start(new ProcessStartInfo(Path.GetFullPath(folder)) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppMessageBox.Show(this, "The destination could not be opened.\n\n" + ex.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ClearHistory()
    {
        if (AppMessageBox.Show(this, "Clear all recorded download history? Downloaded files, the queue and the download archive will not be changed.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var error = _store.Clear();
        RefreshHistory();
        if (error is not null)
            AppMessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
