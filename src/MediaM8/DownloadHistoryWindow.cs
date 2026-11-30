using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class DownloadHistoryWindow : Form
{
    private readonly DownloadHistoryStore _store;
    private readonly TextBox _search = new();
    private readonly ComboBox _outcome = new();
    private readonly Button _reset = new();
    private DownloadHistoryEntry[] _entries = [];
    private string? _readError;
    private bool _updatingFilters;
    private readonly ListView _items = new();
    private readonly TextBox _details = new();
    private readonly Label _status = new();
    private readonly Button _openFolder = new();
    private readonly Button _clear = new();
    private readonly Button _export = new();

    public DownloadHistoryWindow(DownloadHistoryStore store)
    {
        _store = store;
        Text = "Media M8 Download History";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 506);
        MinimumSize = new Size(640, 446);
        Font = new Font("Segoe UI", 9f);

        var searchLabel = new Label { Text = "&Search:", TabIndex = 0 };
        searchLabel.SetBounds(20, 23, 60, 24);
        _search.SetBounds(80, 20, 325, 26);
        _search.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _search.AccessibleName = "Search title or URL";
        _search.TabIndex = 1;

        var outcomeLabel = new Label { Text = "&Outcome:", TabIndex = 2 };
        outcomeLabel.SetBounds(420, 23, 65, 24);
        outcomeLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _outcome.SetBounds(485, 20, 150, 26);
        _outcome.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _outcome.DropDownStyle = ComboBoxStyle.DropDownList;
        _outcome.AccessibleName = "Filter by outcome";
        _outcome.TabIndex = 3;
        _outcome.Items.Add("All outcomes");
        foreach (var state in DownloadHistoryFilter.Outcomes)
            _outcome.Items.Add(FormatState(state));
        _outcome.SelectedIndex = 0;

        _reset.Text = "&Reset";
        _reset.SetBounds(645, 17, 95, 32);
        _reset.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _reset.TabIndex = 4;
        _search.TextChanged += (_, _) => ApplyFilters();
        _outcome.SelectedIndexChanged += (_, _) => ApplyFilters();
        _reset.Click += (_, _) => ResetFilters();
        Controls.AddRange([searchLabel, _search, outcomeLabel, _outcome, _reset]);

        _items.SetBounds(20, 66, 720, 205);
        _items.TabIndex = 5;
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

        _details.SetBounds(20, 283, 720, 128);
        _details.TabIndex = 6;
        _details.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _details.Multiline = true;
        _details.ReadOnly = true;
        _details.ScrollBars = ScrollBars.Vertical;
        _details.AccessibleName = "Selected download details";
        Controls.Add(_details);

        _status.SetBounds(20, 421, 720, 24);
        _status.TabStop = false;
        _status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _status.AutoEllipsis = true;
        Controls.Add(_status);

        _openFolder.Text = "Open folder";
        _openFolder.SetBounds(20, 459, 115, 32);
        _openFolder.TabIndex = 7;
        _openFolder.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _openFolder.Click += (_, _) => OpenSelectedFolder();
        Controls.Add(_openFolder);

        _clear.Text = "Clear history";
        _clear.SetBounds(145, 459, 115, 32);
        _clear.TabIndex = 8;
        _clear.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _clear.Click += (_, _) => ClearHistory();
        Controls.Add(_clear);

        var refresh = new Button { Text = "Refresh" };
        refresh.SetBounds(270, 459, 90, 32);
        refresh.TabIndex = 9;
        refresh.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        refresh.Click += (_, _) => RefreshHistory();
        Controls.Add(refresh);

        _export.Text = "Export view...";
        _export.SetBounds(370, 459, 125, 32);
        _export.TabIndex = 10;
        _export.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _export.AccessibleName = "Export current history view as CSV";
        _export.Click += (_, _) => ExportView();
        Controls.Add(_export);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
        close.SetBounds(650, 459, 90, 32);
        close.TabIndex = 11;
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
        _readError = _store.Read(out _entries);
        ApplyFilters();
    }

    private void ResetFilters()
    {
        _updatingFilters = true;
        try
        {
            _search.Clear();
            _outcome.SelectedIndex = 0;
        }
        finally { _updatingFilters = false; }
        ApplyFilters();
        _search.Focus();
    }

    private void ApplyFilters()
    {
        if (_updatingFilters) return;

        var selected = Selected;
        DownloadQueueState? outcome = _outcome.SelectedIndex > 0
            ? DownloadHistoryFilter.Outcomes[_outcome.SelectedIndex - 1]
            : null;
        var visible = DownloadHistoryFilter.Apply(_entries, _search.Text, outcome);
        var filtered = !string.IsNullOrWhiteSpace(_search.Text) || outcome.HasValue;

        // Prefer the same record instance while filtering the current snapshot.
        // On refresh, the store deserializes new instances; fall back to value equality.
        var selectedIndex = selected is null ? -1 : Array.FindIndex(visible, e => ReferenceEquals(e, selected));
        if (selected is not null && selectedIndex < 0 && !_entries.Any(e => ReferenceEquals(e, selected)))
            selectedIndex = Array.FindIndex(visible, e => e == selected);

        _items.BeginUpdate();
        try
        {
            _items.Items.Clear();
            for (var index = 0; index < visible.Length; index++)
            {
                var entry = visible[index];
                var row = new ListViewItem(entry.RecordedAtUtc.ToLocalTime().ToString("g")) { Tag = entry };
                row.SubItems.Add(FormatState(entry.State));
                row.SubItems.Add(entry.Request.DisplayName);
                _items.Items.Add(row);
                if (index == selectedIndex)
                    row.Selected = true;
            }
        }
        finally { _items.EndUpdate(); }

        _reset.Enabled = _search.Text.Length > 0 || outcome.HasValue;
        // Clear history always refers to the entire store, not the filtered view.
        _clear.Enabled = _readError is null && _entries.Length > 0;
        _export.Enabled = _readError is null && visible.Length > 0;
        _status.Text = _readError is not null ? "History unavailable. See details."
            : _entries.Length == 0 ? "No recorded download requests."
            : visible.Length == 0 ? $"No matching records (0 of {_entries.Length})."
            : filtered ? $"{visible.Length} of {_entries.Length} recorded download requests."
            : $"{_entries.Length} recorded download requests.";
        ShowSelection();
    }

    private static string FormatState(DownloadQueueState state) =>
        state == DownloadQueueState.CompletedWithSkips ? "With skips" : state.ToString();

    private void ShowSelection()
    {
        var entry = Selected;
        _openFolder.Enabled = _readError is null && entry is not null;
        if (_readError is not null)
        {
            _details.Text = _readError;
            return;
        }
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
        if (_readError is not null || Selected is not { } entry) return;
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

    private void ExportView()
    {
        if (_readError is not null || _items.Items.Count == 0) return;

        // Snapshot the exact visible order before modal dialogs allow refreshes.
        var entries = _items.Items.Cast<ListViewItem>()
            .Select(row => (DownloadHistoryEntry)row.Tag!).ToArray();
        using var dialog = new SaveFileDialog
        {
            Title = $"Export current history view ({entries.Length} recorded requests)",
            Filter = "CSV files (*.csv)|*.csv",
            DefaultExt = "csv",
            AddExtension = true,
            FileName = "MediaM8-history.csv",
            CheckPathExists = true,
            ValidateNames = true,
            OverwritePrompt = false,
            RestoreDirectory = true
        };

        try
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                _status.Text = "Export canceled. No file was written.";
                return;
            }

            var path = Path.GetFullPath(dialog.FileName);
            if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a destination with a .csv extension.");

            var overwrite = File.Exists(path);
            if (overwrite && AppMessageBox.Show(this,
                    $"Replace this existing CSV file?\n\n{path}",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                _status.Text = "Export canceled. No file was written.";
                return;
            }

            DownloadHistoryCsv.Save(path, entries, overwrite);
            AppMessageBox.Show(this,
                $"Exported {entries.Length} recorded download requests to:\n\n{path}\n\nRecorded outcomes only; output files have not been verified. The CSV contains private links and paths.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppMessageBox.Show(this, "History could not be exported.\n\n" + ex.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ClearHistory()
    {
        if (_readError is not null || _entries.Length == 0) return;
        if (AppMessageBox.Show(this, "Clear all recorded download history, including records hidden by filters? Downloaded files, the queue and the download archive will not be changed.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var error = _store.Clear();
        RefreshHistory();
        if (error is not null)
            AppMessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
