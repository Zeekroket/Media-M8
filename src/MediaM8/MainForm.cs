using System.Diagnostics;
using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace MediaM8;

internal sealed class MainForm : Form
{
    private const string HelpUrl =
        "https://github.com/Zeekroket/Media-M8/blob/main/HELP.md";

    private static readonly HttpClient ThumbnailHttpClient = new();

    private readonly SessionLogger _logger;
    private readonly DownloadQueueModel _downloadQueue = new();
    private readonly QueueStore _queueStore;
    private readonly DownloadPresetStore _presetStore = new(AppPaths.PresetsPath);
    private readonly DownloadHistoryStore _historyStore = new(AppPaths.HistoryPath);
    private bool _historyWarningShown;
    private bool _queueSaved = true;
    private string? _queueStorageError;

    private readonly MenuStrip _mainMenu = new();
    private readonly ToolStripMenuItem _checkUpdatesItem =
        new("Check for Updates");
    private readonly ToolStripMenuItem _updateNoticeItem =
        new("Update available")
        {
            Alignment = ToolStripItemAlignment.Right,
            Available = false
        };
    private readonly System.Windows.Forms.Timer _updateTimer =
        new() { Interval = 30_000 };
    private readonly CancellationTokenSource _updateCancellation = new();
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromDays(7);
    private static string UpdateCachePath =>
        AppPaths.UpdateCachePath;
    private DateTimeOffset? _lastSuccessfulUpdateCheckUtc;
    private sealed record UpdateCheckCache(
        DateTimeOffset CheckedAtUtc,
        UpdateCheckResult Result);

    private bool _updateCheckInProgress;
    private UpdateCheckResult? _availableUpdate;
    private readonly ToolStripMenuItem _matchSystemThemeItem =
        new("Match System");
    private readonly ToolStripMenuItem _lightThemeItem = new("Light");
    private readonly ToolStripMenuItem _darkThemeItem = new("Dark");
    private readonly TextBox _txtUrl = new();
    private readonly Button _btnPaste = new();
    private readonly Label _clipboardHint = new();
    private readonly GroupBox _previewGroup = new();
    private readonly PictureBox _previewThumbnail = new();
    private readonly Label _previewTitle = new();
    private readonly Label _previewInfo = new();
    private readonly TextBox _txtFolder = new();
    private readonly RadioButton _radioMp3 = new();
    private readonly RadioButton _radioVideo = new();
    private readonly ComboBox _cmbVideoQuality = new();
    private readonly ComboBox _cmbAudioQuality = new();
    private readonly CheckBox _chkPlaylist = new();
    private readonly CheckBox _chkArchive = new();
    private readonly CheckBox _chkOpenFolder = new();
    private readonly Button _btnBrowse = new();
    private readonly Button _btnDownload = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnDetails = new();
    private readonly Button _btnOpenCompletedFolder = new();
    private readonly TextBox _txtLog = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Label _status = new();

    private Process? _downloadProcess;
    private CancellationTokenSource? _itemCancellation;
    private CancellationTokenSource? _previewCancellation;
    private QueueWindow? _queueWindow;
    private DownloadHistoryWindow? _historyWindow;
    private DownloadQueueItem? _activeQueueItem;
    private bool _queueWorkerRunning;
    private bool _bulkAdding;
    private bool _exitRequested;
    private bool _exitPromptOpen;
    private bool _stopRequested;
    private int _currentItemIndex = 1;
    private int _currentItemCount = 1;
    private DownloadProgressSnapshot _currentProgress = new(
        DownloadPhase.Preparing,
        null,
        null,
        null,
        null,
        null,
        "preparing");
    private bool _isBusy;
    private bool _setupInProgress;
    private bool _applicationUpdateInProgress;
    private bool _detailsVisible;
    private bool _mainLayoutReady;
    private FormWindowState _lastNonMinimizedState = FormWindowState.Normal;
    private string? _completedFolder;

    public MainForm(SessionLogger logger, QueueStore queueStore, bool showUpdateComplete = false)
    {
        _logger = logger;
        _queueStore = queueStore;

        Text = $"{AppInfo.Name} {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(760, 535);
        Font = new Font("Segoe UI", 9f);

        BuildUi();
        RestoreDownloadPreferences();
        ConfigureKeyboardNavigation();
        WindowLayout.Prepare(this, minimumClientSize: true);
        Load += (_, _) =>
        {
            _mainLayoutReady = true;
            _lastNonMinimizedState = WindowState;
            LayoutMainWindow();
        };
        Resize += (_, _) => MainWindowResized();
        _queueStorageError = _queueStore.LoadInto(_downloadQueue);
        _queueSaved = _queueStorageError is null;
        UpdateQueueButtonText();
        _downloadQueue.Changed += DownloadQueue_Changed;
        ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
        ApplyCurrentTheme();
        FormClosing += MainForm_FormClosing;
        Activated += (_, _) => RefreshClipboardHint();
        Deactivate += (_, _) => _clipboardHint.Visible = false;
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Stop();
            await CheckForUpdatesInBackgroundAsync();

            if (!IsDisposed && !Disposing && !_updateCancellation.IsCancellationRequested)
            {
                ScheduleNextUpdateCheck();
                _updateTimer.Start();
            }
        };
        Shown += async (_, _) =>
        {
            // The restarted application owns its notification; the helper does not show it.
            if (showUpdateComplete)
            {
                showUpdateComplete = false;
                AppMessageBox.Show(this, "The portable update has been applied. Media M8 has been restarted.",
                    "Update complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            if (_queueStorageError is { } storageError)
            {
                try { _logger.Write(storageError, "QUEUE"); } catch { /* Storage errors must not prevent normal use. */ }
                AppMessageBox.Show(this, storageError, "Queue storage unavailable",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            RestoreUpdateCheckCache();
            await EnsureFirstRunSetupAsync();
            if (!IsDisposed && !Disposing && !_queueWorkerRunning)
            {
                if (_downloadQueue.PendingCount > 0 && _downloadQueue.IsPaused)
                    _status.Text = $"Queue restored · {_downloadQueue.PendingCount} waiting. Open Queue to resume.";
                else if (_downloadQueue.Items.Any(item => item.State == DownloadQueueState.Stopped))
                    _status.Text = "Queue restored · Open Queue to retry stopped items.";
                else if (_downloadQueue.IsPaused)
                    _status.Text = "Queue paused.";
            }
            if (!IsDisposed && !Disposing)
            {
                _updateTimer.Start();
                RefreshClipboardHint();
            }
        };
    }

    private void BuildUi()
    {
        BuildMainMenu();

        Controls.Add(NewLabel("Link to download", 20, 44));

        _clipboardHint.Text = "Link detected on clipboard — click Paste.";
        _clipboardHint.SetBounds(200, 44, 540, 20);
        _clipboardHint.TextAlign = ContentAlignment.MiddleRight;
        _clipboardHint.AutoEllipsis = true;
        _clipboardHint.Visible = false;
        Controls.Add(_clipboardHint);

        _txtUrl.Location = new Point(20, 67);
        _txtUrl.Size = new Size(625, 25);
        _txtUrl.TextChanged += (_, _) => _clipboardHint.Visible = false;
        _txtUrl.TextChanged += UrlTextBox_TextChanged;
        Controls.Add(_txtUrl);

        _btnPaste.Text = "Paste";
        _btnPaste.Location = new Point(655, 65);
        _btnPaste.Size = new Size(85, 29);
        _btnPaste.Click += (_, _) => PasteLinkFromClipboard();
        Controls.Add(_btnPaste);

        _previewGroup.Text = "Preview";
        _previewGroup.Location = new Point(20, 102);
        _previewGroup.Size = new Size(720, 62);
        Controls.Add(_previewGroup);

        _previewThumbnail.Location = new Point(15, 16);
        _previewThumbnail.Size = new Size(72, 40);
        _previewThumbnail.SizeMode = PictureBoxSizeMode.Zoom;
        _previewThumbnail.Visible = false;
        _previewGroup.Controls.Add(_previewThumbnail);

        _previewTitle.Location = new Point(100, 18);
        _previewTitle.Size = new Size(605, 20);
        _previewTitle.AutoEllipsis = true;
        _previewTitle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        _previewGroup.Controls.Add(_previewTitle);

        _previewInfo.Location = new Point(100, 38);
        _previewInfo.Size = new Size(605, 18);
        _previewInfo.AutoEllipsis = true;
        _previewGroup.Controls.Add(_previewInfo);

        var groupType = NewGroupBox("Download as", 20, 174, 300, 75);
        Controls.Add(groupType);

        _radioMp3.Text = "MP3";
        _radioMp3.Location = new Point(15, 26);
        _radioMp3.Size = new Size(85, 28);
        _radioMp3.AutoSize = false;
        _radioMp3.CheckAlign = ContentAlignment.MiddleLeft;
        _radioMp3.TextAlign = ContentAlignment.MiddleLeft;
        _radioMp3.Checked = true;
        groupType.Controls.Add(_radioMp3);

        _radioVideo.Text = "Video";
        _radioVideo.Location = new Point(105, 26);
        _radioVideo.Size = new Size(85, 28);
        _radioVideo.AutoSize = false;
        _radioVideo.CheckAlign = ContentAlignment.MiddleLeft;
        _radioVideo.TextAlign = ContentAlignment.MiddleLeft;
        groupType.Controls.Add(_radioVideo);

        var groupVideoQuality = NewGroupBox("Video quality", 550, 174, 190, 75);
        Controls.Add(groupVideoQuality);

        _cmbVideoQuality.Location = new Point(20, 29);
        _cmbVideoQuality.Size = new Size(145, 25);
        _cmbVideoQuality.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbVideoQuality.Items.AddRange(DownloadPresetStore.VideoQualities);
        _cmbVideoQuality.SelectedIndex = 0;
        _cmbVideoQuality.Enabled = false;
        groupVideoQuality.Controls.Add(_cmbVideoQuality);

        var groupAudioQuality = NewGroupBox("Audio quality", 340, 174, 190, 75);
        Controls.Add(groupAudioQuality);

        _cmbAudioQuality.Location = new Point(20, 29);
        _cmbAudioQuality.Size = new Size(145, 25);
        _cmbAudioQuality.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbAudioQuality.Items.AddRange(DownloadPresetStore.AudioQualities);
        _cmbAudioQuality.SelectedIndex = 0;
        groupAudioQuality.Controls.Add(_cmbAudioQuality);

        _radioMp3.CheckedChanged += (_, _) => UpdateQualityControls();
        _radioVideo.CheckedChanged += (_, _) => UpdateQualityControls();

        Controls.Add(NewLabel("Save to", 20, 269));

        _txtFolder.Location = new Point(20, 292);
        _txtFolder.Size = new Size(625, 25);
        _txtFolder.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            AppInfo.Name);
        Controls.Add(_txtFolder);

        _btnBrowse.Text = "Browse...";
        _btnBrowse.Location = new Point(655, 290);
        _btnBrowse.Size = new Size(85, 29);
        _btnBrowse.Click += BrowseButton_Click;
        Controls.Add(_btnBrowse);

        _chkPlaylist.Text = "Download playlist";
        _chkPlaylist.Location = new Point(20, 339);
        _chkPlaylist.AutoSize = true;
        _chkPlaylist.Checked = false;
        _chkPlaylist.CheckedChanged += UrlTextBox_TextChanged;
        Controls.Add(_chkPlaylist);

        _chkArchive.Text = "Skip items I've downloaded before";
        _chkArchive.Location = new Point(200, 339);
        _chkArchive.AutoSize = true;
        _chkArchive.Checked = true;
        Controls.Add(_chkArchive);

        _chkOpenFolder.Text = "Open folder when finished";
        _chkOpenFolder.Location = new Point(560, 339);
        _chkOpenFolder.AutoSize = true;
        Controls.Add(_chkOpenFolder);

        _btnDownload.Text = "DOWNLOAD";
        _btnDownload.Location = new Point(20, 374);
        _btnDownload.Size = new Size(580, 42);
        _btnDownload.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _btnDownload.Click += DownloadButton_Click;
        Controls.Add(_btnDownload);

        _btnStop.Text = "STOP";
        _btnStop.Location = new Point(610, 374);
        _btnStop.Size = new Size(130, 42);
        _btnStop.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _btnStop.Visible = true;
        _btnStop.Enabled = false;
        _btnStop.Click += StopButton_Click;
        Controls.Add(_btnStop);
        _btnStop.BringToFront();

        _btnDetails.Text = "Details";
        _btnDetails.Location = new Point(20, 430);
        _btnDetails.Size = new Size(90, 29);
        _btnDetails.Click += (_, _) => ToggleDetails();
        Controls.Add(_btnDetails);

        _btnOpenCompletedFolder.Text = "Open folder";
        _btnOpenCompletedFolder.Location = new Point(120, 430);
        _btnOpenCompletedFolder.Size = new Size(110, 29);
        _btnOpenCompletedFolder.Visible = false;
        _btnOpenCompletedFolder.Click += (_, _) =>
        {
            if (_completedFolder is { } folder)
            {
                OpenDownloadFolder(folder);
            }
        };
        Controls.Add(_btnOpenCompletedFolder);

        _txtLog.Location = new Point(20, 467);
        _txtLog.Size = new Size(720, 150);
        _txtLog.Multiline = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        _txtLog.ReadOnly = true;
        _txtLog.Text = DiagnosticPrivacy.SharingNotice + Environment.NewLine;
        _txtLog.WordWrap = false;
        _txtLog.Font = new Font("Consolas", 9f);
        _txtLog.Visible = false;
        Controls.Add(_txtLog);

        _progressBar.Location = new Point(20, 472);
        _progressBar.Size = new Size(720, 18);
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 100;
        _progressBar.Value = 0;
        _progressBar.Style = ProgressBarStyle.Continuous;
        Controls.Add(_progressBar);

        _status.Text = "Ready.";
        _status.Location = new Point(20, 496);
        _status.Size = new Size(720, 20);
        _status.AutoEllipsis = true;
        Controls.Add(_status);
    }

    private void RestoreDownloadPreferences()
    {
        var folder = AppSettings.Read("DownloadFolder");
        if (!string.IsNullOrWhiteSpace(folder) &&
            Path.IsPathFullyQualified(folder) && Directory.Exists(folder))
        {
            _txtFolder.Text = folder;
        }

        var mode = AppSettings.Read("DownloadMode");
        if (mode == "Video")
        {
            _radioVideo.Checked = true;
        }
        else
        {
            _radioMp3.Checked = true;
        }

        RestoreQuality(_cmbAudioQuality, AppSettings.Read("AudioQuality"));
        RestoreQuality(_cmbVideoQuality, AppSettings.Read("VideoQuality"));
        UpdateQualityControls();
    }

    private static void RestoreQuality(ComboBox combo, string? value)
    {
        if (value is not null && combo.Items.Contains(value))
        {
            combo.SelectedItem = value;
        }
    }

    private void SaveDownloadPreferences()
    {
        var folder = _txtFolder.Text.Trim();
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads", AppInfo.Name);
        }

        AppSettings.Write(
            ("DownloadFolder", folder),
            ("DownloadMode", _radioMp3.Checked ? "MP3" : "Video"),
            ("AudioQuality", _cmbAudioQuality.SelectedItem?.ToString() ?? "Best (VBR 0)"),
            ("VideoQuality", _cmbVideoQuality.SelectedItem?.ToString() ?? "Best"));
    }

    private void ConfigureKeyboardNavigation()
    {
        _txtUrl.AccessibleName = "Link to download";
        _txtFolder.AccessibleName = "Save to";
        _cmbAudioQuality.AccessibleName = "Audio quality";
        _cmbVideoQuality.AccessibleName = "Video quality";
        _txtLog.AccessibleName = "Technical download log";
        _progressBar.AccessibleName = "Download progress";
        _status.AccessibleName = "Download status";
        _previewGroup.TabStop = false;
        _txtUrl.TabIndex = 0;
        _btnPaste.TabIndex = 1;
        _radioMp3.Parent!.TabIndex = 2;
        _radioMp3.TabIndex = 0;
        _radioVideo.TabIndex = 1;
        _cmbAudioQuality.Parent!.TabIndex = 3;
        _cmbVideoQuality.Parent!.TabIndex = 4;
        _txtFolder.TabIndex = 5;
        _btnBrowse.TabIndex = 6;
        _chkPlaylist.TabIndex = 7;
        _chkArchive.TabIndex = 8;
        _chkOpenFolder.TabIndex = 9;
        _btnDownload.TabIndex = 10;
        _btnStop.TabIndex = 11;
        _btnDetails.TabIndex = 12;
        _btnOpenCompletedFolder.TabIndex = 13;
        _txtLog.TabIndex = 14;
        Shown += (_, _) => _txtUrl.Focus();
    }

    private void ToggleDetails()
    {
        _detailsVisible = !_detailsVisible;
        _txtLog.Visible = _detailsVisible;
        _btnDetails.Text = _detailsVisible
            ? "Hide details"
            : "Details";

        AutoScrollPosition = new Point(0, 0);
        if (WindowState == FormWindowState.Normal)
        {
            RestoreCompactWindow();
        }
        LayoutMainWindow();
    }

    private void RestoreCompactWindow()
    {
        var targetHeight = _detailsVisible ? 694 : 535;
        WindowLayout.SetClientSize(this, 760, targetHeight, minimumClientSize: true);
    }

    private void MainWindowResized()
    {
        if (!_mainLayoutReady || WindowState == FormWindowState.Minimized)
        {
            return;
        }

        var restored = _lastNonMinimizedState == FormWindowState.Maximized &&
            WindowState == FormWindowState.Normal;
        _lastNonMinimizedState = WindowState;

        if (restored)
        {
            // Windows may restore old bounds after the display scale changes.
            // Reapply the normal client size after the native restore completes.
            BeginInvoke(new Action(() =>
            {
                if (!IsDisposed && WindowState == FormWindowState.Normal)
                {
                    RestoreCompactWindow();
                    LayoutMainWindow();
                }
            }));
        }

        LayoutMainWindow();
    }

    private void LayoutMainWindow()
    {
        if (!_mainLayoutReady || WindowState == FormWindowState.Minimized)
        {
            return;
        }

        int P(int value) => WindowLayout.Pixels(this, value);
        var extraWidth = Math.Max(0, ClientSize.Width - P(760));
        var baseHeight = _detailsVisible ? 694 : 535;
        var extraHeight = Math.Max(0, ClientSize.Height - P(baseHeight));
        var scroll = AutoScrollPosition;
        var left = P(20) + scroll.X;

        SuspendLayout();
        try
        {
            _clipboardHint.Width = P(540) + extraWidth;
            _txtUrl.Width = P(625) + extraWidth;
            _btnPaste.Left = P(655) + extraWidth + scroll.X;
            _previewGroup.Width = P(720) + extraWidth;

            var typeGroup = _radioMp3.Parent!;
            var audioGroup = _cmbAudioQuality.Parent!;
            var videoGroup = _cmbVideoQuality.Parent!;
            var firstExtra = extraWidth / 3;
            var secondExtra = extraWidth / 3;
            typeGroup.Width = P(300) + firstExtra;
            // Keep the native radio glyph inside its paint bounds at high DPI.
            _radioMp3.SetBounds(P(15), P(26), P(85), P(28));
            _radioVideo.SetBounds(P(105), P(26), P(85), P(28));
            _radioMp3.Padding = new Padding(P(5), 0, P(3), 0);
            _radioVideo.Padding = new Padding(P(5), 0, P(3), 0);
            _radioMp3.Invalidate();
            _radioVideo.Invalidate();
            audioGroup.Left = P(340) + firstExtra + scroll.X;
            audioGroup.Width = P(190) + secondExtra;
            videoGroup.Left = P(550) + firstExtra + secondExtra + scroll.X;
            videoGroup.Width = P(190) + extraWidth - firstExtra - secondExtra;
            _cmbAudioQuality.Width = audioGroup.Width - P(45);
            _cmbVideoQuality.Width = videoGroup.Width - P(45);

            _txtFolder.Width = P(625) + extraWidth;
            _btnBrowse.Left = P(655) + extraWidth + scroll.X;
            _chkArchive.Left = P(200) + extraWidth / 3 + scroll.X;
            _chkOpenFolder.Left = P(560) + extraWidth + scroll.X;
            _btnDownload.Width = P(580) + extraWidth;
            _btnStop.Left = P(610) + extraWidth + scroll.X;
            _txtLog.Width = P(720) + extraWidth;
            _txtLog.Height = P(150) + (_detailsVisible ? extraHeight : 0);

            _progressBar.SetBounds(left,
                P(_detailsVisible ? 631 : 472) + extraHeight + scroll.Y,
                P(720) + extraWidth, P(18));
            _status.SetBounds(left,
                P(_detailsVisible ? 655 : 496) + extraHeight + scroll.Y,
                P(720) + extraWidth, P(20));

            SetPreviewTextLayout(_previewThumbnail.Visible);
        }
        finally
        {
            ResumeLayout(false);
        }
    }

    private void BuildMainMenu()
    {
        _mainMenu.Dock = DockStyle.Top;

        var fileMenu = new ToolStripMenuItem("&File");
        var openDownloadFolderItem = new ToolStripMenuItem(
            "Open download folder",
            null,
            (_, _) => OpenDownloadFolder());
        var exitItem = new ToolStripMenuItem(
            "Exit",
            null,
            (_, _) => Close());

        fileMenu.DropDownItems.Add(openDownloadFolderItem);
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(exitItem);

        var toolsMenu = new ToolStripMenuItem("&Tools");
        var checkDownloadToolsItem = new ToolStripMenuItem(
            "Check download tools");
        checkDownloadToolsItem.Click += async (_, _) =>
        {
            await CheckDownloadToolsAsync();
        };

        var updateDownloadToolsItem = new ToolStripMenuItem(
            "Update download tools");
        updateDownloadToolsItem.Click += async (_, _) =>
        {
            await UpdateDownloadToolsAsync();
        };

        var openLogsItem = new ToolStripMenuItem(
            "Open logs",
            null,
            (_, _) => OpenLogsFolder());

        var appearanceMenu = new ToolStripMenuItem(
            "Appearance");
        _matchSystemThemeItem.Click += (_, _) =>
            ThemeManager.SetTheme(AppTheme.MatchSystem);
        _lightThemeItem.Click += (_, _) =>
            ThemeManager.SetTheme(AppTheme.Light);
        _darkThemeItem.Click += (_, _) =>
            ThemeManager.SetTheme(AppTheme.Dark);
        appearanceMenu.DropDownItems.Add(_matchSystemThemeItem);
        appearanceMenu.DropDownItems.Add(new ToolStripSeparator());
        appearanceMenu.DropDownItems.Add(_lightThemeItem);
        appearanceMenu.DropDownItems.Add(_darkThemeItem);

        toolsMenu.DropDownItems.Add(checkDownloadToolsItem);
        toolsMenu.DropDownItems.Add(updateDownloadToolsItem);
        toolsMenu.DropDownItems.Add(new ToolStripSeparator());
        toolsMenu.DropDownItems.Add(appearanceMenu);
        toolsMenu.DropDownItems.Add(openLogsItem);
        toolsMenu.DropDownItems.Add(new ToolStripMenuItem("Clean up old logs...", null,
            (_, _) => CleanUpOldLogs()));

        var presetsMenu = new ToolStripMenuItem("&Presets");
        var builtInPresets = new ToolStripMenuItem("Built-in presets");

        var mp3BestPreset = new ToolStripMenuItem(
            "MP3 — Best quality",
            null,
            (_, _) => ApplyPreset(downloadAsMp3: true, quality: "Best (VBR 0)"));
        var mp3320Preset = new ToolStripMenuItem(
            "MP3 — 320 kbps",
            null,
            (_, _) => ApplyPreset(downloadAsMp3: true, quality: "320 kbps"));
        var videoBestPreset = new ToolStripMenuItem(
            "Video — Best quality",
            null,
            (_, _) => ApplyPreset(downloadAsMp3: false, quality: "Best"));
        var video1080Preset = new ToolStripMenuItem(
            "Video — 1080p",
            null,
            (_, _) => ApplyPreset(downloadAsMp3: false, quality: "1080p"));

        builtInPresets.DropDownItems.Add(mp3BestPreset);
        builtInPresets.DropDownItems.Add(mp3320Preset);
        builtInPresets.DropDownItems.Add(new ToolStripSeparator());
        builtInPresets.DropDownItems.Add(videoBestPreset);
        builtInPresets.DropDownItems.Add(video1080Preset);

        var customPresets = new ToolStripMenuItem("Custom presets");
        var removePresets = new ToolStripMenuItem("Remove custom preset");
        var savePreset = new ToolStripMenuItem("Save current as preset...", null,
            (_, _) => SaveCustomPreset());
        presetsMenu.DropDownItems.Add(builtInPresets);
        presetsMenu.DropDownItems.Add(customPresets);
        presetsMenu.DropDownItems.Add(new ToolStripSeparator());
        presetsMenu.DropDownItems.Add(savePreset);
        presetsMenu.DropDownItems.Add(removePresets);
        presetsMenu.DropDownOpening += (_, _) => RefreshCustomPresets(customPresets, removePresets, savePreset);

        var queueMenu = new ToolStripMenuItem("&Queue");
        var openQueueItem = new ToolStripMenuItem(
            "Open Queue",
            null,
            (_, _) => OpenQueueWindow());
        queueMenu.DropDownItems.Add(openQueueItem);
        var addMultipleLinks = new ToolStripMenuItem("Add multiple links...");
        addMultipleLinks.Click += async (_, _) => await AddMultipleLinksAsync();
        queueMenu.DropDownItems.Add(addMultipleLinks);
        queueMenu.DropDownOpening += (_, _) => addMultipleLinks.Enabled = !_isBusy && !_bulkAdding && !_exitRequested;
        queueMenu.DropDownItems.Add(new ToolStripMenuItem("Download History", null,
            (_, _) => OpenHistoryWindow()));

        var helpMenu = new ToolStripMenuItem("&Help");

        var helpItem = new ToolStripMenuItem(
            "Media M8 Help",
            null,
            (_, _) => OpenHelp())
        {
            ShortcutKeyDisplayString = "F1"
        };
        _checkUpdatesItem.Click += async (_, _) => await CheckForUpdatesAsync();
        _updateNoticeItem.Click += async (_, _) =>
        {
            if (_availableUpdate is { } result)
            {
                await ShowAvailableUpdateAsync(result);
            }
        };

        var aboutItem = new ToolStripMenuItem(
            "About Media M8",
            null,
            (_, _) => AboutDialog.Show(this));

        helpMenu.DropDownItems.Add(helpItem);
        helpMenu.DropDownItems.Add(_checkUpdatesItem);
        helpMenu.DropDownItems.Add(new ToolStripSeparator());
        helpMenu.DropDownItems.Add(aboutItem);

        _mainMenu.Items.AddRange(
            new ToolStripItem[]
            {
                fileMenu,
                toolsMenu,
                presetsMenu,
                queueMenu,
                helpMenu,
                _updateNoticeItem
            });

        MainMenuStrip = _mainMenu;
        Controls.Add(_mainMenu);
    }

    private void ThemeManager_ThemeChanged(
        object? sender,
        EventArgs e)
    {
        ApplyCurrentTheme();
    }

    private void ApplyCurrentTheme()
    {
        ThemeManager.Apply(this);
        ThemeManager.ApplyMenu(_mainMenu);
        ThemeManager.ApplyProgressBar(_progressBar);

        _matchSystemThemeItem.Checked =
            ThemeManager.CurrentTheme == AppTheme.MatchSystem;
        _lightThemeItem.Checked =
            ThemeManager.CurrentTheme == AppTheme.Light;
        _darkThemeItem.Checked =
            ThemeManager.CurrentTheme == AppTheme.Dark;

        Invalidate(invalidateChildren: true);
        Update();
    }

    private void DownloadQueue_Changed(
        object? sender,
        EventArgs e)
    {
        PersistQueue();
        UpdateQueueButtonText();

        if (_downloadQueue.IsPaused &&
            !_queueWorkerRunning)
        {
            _status.Text = _downloadQueue.PendingCount > 0
                ? $"Queue paused · {_downloadQueue.PendingCount} waiting."
                : "Queue paused.";
        }
    }

    private void PersistQueue()
    {
        var error = _queueStore.Save(_downloadQueue);
        _queueSaved = error is null;
        if (error is not null && _queueStorageError is null)
        {
            try { _logger.Write(error, "QUEUE"); } catch { /* Storage errors must not interrupt the worker. */ }
            // Do not enter a modal message loop inside a queue state transition.
            BeginInvoke(new Action(() =>
            {
                if (!IsDisposed && !Disposing && !_exitRequested && !_queueSaved)
                    AppMessageBox.Show(this, error, "Queue changes not saved",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }));
        }
        _queueStorageError = error;
    }

    private void OpenHistoryWindow()
    {
        if (_historyWindow is { IsDisposed: false } existing)
        {
            if (existing.WindowState == FormWindowState.Minimized)
                existing.WindowState = FormWindowState.Normal;
            existing.RefreshHistory();
            existing.Activate();
            return;
        }

        var window = new DownloadHistoryWindow(_historyStore);
        _historyWindow = window;
        window.FormClosed += (_, _) => _historyWindow = null;
        window.Show(this);
    }

    private void RecordHistory(DownloadQueueItem item)
    {
        var error = _historyStore.Record(new DownloadHistoryEntry(
            DateTimeOffset.UtcNow, item.Request, item.State, item.StatusDetail));
        if (error is not null)
        {
            AddUiLog("Download history was not saved: " + error);
            if (!_historyWarningShown && !_exitRequested)
            {
                _historyWarningShown = true;
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed && !Disposing && !_exitRequested)
                        AppMessageBox.Show(this, "The download outcome was not saved to history.\n\n" + error,
                            "Download history", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }));
            }
        }
        else
            _historyWarningShown = false;

        if (_historyWindow is { IsDisposed: false } window)
            window.RefreshHistory();
    }

    private void OpenQueueWindow()
    {
        if (_queueWindow is not null &&
            !_queueWindow.IsDisposed)
        {
            _queueWindow.Show();
            if (_queueWindow.WindowState == FormWindowState.Minimized)
            {
                _queueWindow.WindowState = FormWindowState.Normal;
            }

            _queueWindow.Activate();
            return;
        }

        var window = new QueueWindow(
            _downloadQueue,
            ProcessDownloadQueueAsync)
        {
            // Place the independent window on the main window's monitor.
            Location = Location
        };

        _queueWindow = window;
        window.Load += (_, _) =>
        {
            // Center after the existing DPI-aware layout has run.
            var area = Screen.FromControl(this).WorkingArea;
            window.Location = new Point(
                Math.Clamp(Left + (Width - window.Width) / 2,
                    area.Left, Math.Max(area.Left, area.Right - window.Width)),
                Math.Clamp(Top + (Height - window.Height) / 2,
                    area.Top, Math.Max(area.Top, area.Bottom - window.Height)));
        };
        window.FormClosed += (_, _) =>
        {
            _queueWindow = null;
        };

        // Do not assign the main form as Owner: owned windows always stay
        // above their owner. MainForm_FormClosing handles the lifetime.
        window.Show();
        window.Activate();
    }

    protected override void WndProc(ref Message m)
    {
        const int WmSettingChange = 0x001A;

        base.WndProc(ref m);

        if (m.Msg == WmSettingChange &&
            ThemeManager.CurrentTheme == AppTheme.MatchSystem)
        {
            ThemeManager.NotifySystemThemeChanged();
        }
    }

    protected override bool ProcessCmdKey(
        ref Message msg,
        Keys keyData)
    {
        if (keyData == Keys.F1)
        {
            OpenHelp();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RefreshCustomPresets(ToolStripMenuItem applyMenu,
        ToolStripMenuItem removeMenu, ToolStripMenuItem saveItem)
    {
        foreach (ToolStripItem item in applyMenu.DropDownItems.Cast<ToolStripItem>().ToArray())
            item.Dispose();
        foreach (ToolStripItem item in removeMenu.DropDownItems.Cast<ToolStripItem>().ToArray())
            item.Dispose();

        var error = _presetStore.Read(out var presets);
        if (error is not null)
        {
            applyMenu.DropDownItems.Add(new ToolStripMenuItem("Custom presets unavailable...", null,
                (_, _) => AppMessageBox.Show(this, error, "Custom presets", MessageBoxButtons.OK, MessageBoxIcon.Warning)));
        }
        else if (presets.Length == 0)
        {
            applyMenu.DropDownItems.Add(new ToolStripMenuItem("(No custom presets)") { Enabled = false });
        }
        else
        {
            foreach (var preset in presets)
            {
                // Ampersands are literal user data, not menu mnemonics.
                var name = preset.Name.Replace("&", "&&");
                var format = preset.DownloadAsMp3 ? "MP3" : "Video";
                applyMenu.DropDownItems.Add(new ToolStripMenuItem(
                    $"{name} ({format} · {preset.Quality})", null,
                    (_, _) => ApplyPreset(preset.DownloadAsMp3, preset.Quality)));
                removeMenu.DropDownItems.Add(new ToolStripMenuItem(name, null,
                    (_, _) => RemoveCustomPreset(preset)));
            }
        }

        saveItem.Enabled = error is null && !_isBusy;
        removeMenu.Enabled = error is null && presets.Length > 0;
        ThemeManager.ApplyMenu(_mainMenu);
    }

    private void SaveCustomPreset()
    {
        if (_isBusy)
            return;

        var mp3 = _radioMp3.Checked;
        var quality = (mp3 ? _cmbAudioQuality : _cmbVideoQuality).SelectedItem?.ToString();
        if (quality is null || !DownloadPresetStore.IsSupportedQuality(mp3, quality))
            return;

        using var dialog = new SavePresetDialog(mp3, quality);
        while (dialog.ShowDialog(this) == DialogResult.OK)
        {
            var error = _presetStore.Add(dialog.PresetName, mp3, quality);
            if (error is null)
                return;

            AppMessageBox.Show(this, error, "Custom presets", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            dialog.DialogResult = DialogResult.None;
        }
    }

    private void RemoveCustomPreset(DownloadPreset preset)
    {
        if (AppMessageBox.Show(this, $"Remove the custom preset '{preset.Name}'?",
                "Remove custom preset", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        var error = _presetStore.Remove(preset);
        if (error is not null)
            AppMessageBox.Show(this, error, "Custom presets", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void ApplyPreset(
        bool downloadAsMp3,
        string quality)
    {
        if (_isBusy)
        {
            AppMessageBox.Show(
                this,
                "Finish or stop the current download first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (!DownloadPresetStore.IsSupportedQuality(downloadAsMp3, quality))
            return;

        if (downloadAsMp3)
        {
            _radioMp3.Checked = true;
            _cmbAudioQuality.SelectedItem = quality;
        }
        else
        {
            _radioVideo.Checked = true;
            _cmbVideoQuality.SelectedItem = quality;
        }

        UpdateQualityControls();
    }

    private async Task CheckDownloadToolsAsync()
    {
        if (_isBusy || _queueWorkerRunning)
        {
            AppMessageBox.Show(
                this,
                "Finish or stop the current download first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var previousStatus = _status.Text;
        _status.Text = "Checking download tools...";

        try
        {
            var toolsDirectory = AppPaths.ToolsDirectory;

            var report = await RuntimeToolHealthChecker.CheckAsync(
                toolsDirectory,
                CancellationToken.None);

            RuntimeToolHealthDialog.Show(
                this,
                report);
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Download tool health check failed: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not check the download tools." +
                Environment.NewLine + Environment.NewLine + ex.Message,
                "Download tool check failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _status.Text = previousStatus;
        }
    }

    private async Task UpdateDownloadToolsAsync()
    {
        if (_isBusy || _queueWorkerRunning)
        {
            AppMessageBox.Show(
                this,
                "Finish or stop the current download first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var confirmation = AppMessageBox.Show(
            this,
            "Media M8 will download fresh copies of its download tools from their official project releases and verify them before use." +
            Environment.NewLine +
            Environment.NewLine +
            "Continue?",
            "Update download tools",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Information);

        if (confirmation != DialogResult.OK)
        {
            return;
        }

        var previousStatus = _status.Text;
        _setupInProgress = true;
        SetUiBusy(true);
        _status.Text = "Updating download tools...";
        AddUiLog(string.Empty);
        AddUiLog("Updating download tools...");

        try
        {
            var toolsDirectory = AppPaths.ToolsDirectory;
            var progress = new Progress<string>(AddUiLog);

            await RuntimeToolManager.RefreshAllToolsAsync(
                toolsDirectory,
                _logger,
                progress,
                CancellationToken.None);

            _status.Text = "Download tools updated.";

            AppMessageBox.Show(
                this,
                "Download tools were updated and verified.",
                "Download tools updated",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Download tool update failed: {ex}",
                "ERROR");
            _status.Text = "Download tool update failed.";

            AppMessageBox.Show(
                this,
                "Media M8 could not update the download tools." +
                Environment.NewLine + Environment.NewLine + ex.Message,
                "Download tool update failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _setupInProgress = false;
            SetUiBusy(false);

            if (_status.Text == "Download tools updated.")
            {
                _status.Text = previousStatus;
            }
        }
    }

    private void UpdateAvailableNotice(UpdateCheckResult result)
    {
        _availableUpdate =
            result.Availability == UpdateAvailability.NewVersionAvailable &&
            result.LatestVersion is not null &&
            !string.IsNullOrWhiteSpace(result.ReleaseUrl)
                ? result
                : null;

        _updateNoticeItem.Text = _availableUpdate is { } update
            ? $"Update available ({update.LatestVersion})"
            : "Update available";
        _updateNoticeItem.Available = _availableUpdate is not null;
    }

    private bool IsAutomaticUpdateCheckDue()
    {
        var now = DateTimeOffset.UtcNow;
        return _lastSuccessfulUpdateCheckUtc is not { } last ||
               last > now ||
               now - last >= UpdateCheckInterval;
    }

    private void ScheduleNextUpdateCheck()
    {
        var delay = UpdateCheckInterval;
        if (!IsAutomaticUpdateCheckDue() &&
            _lastSuccessfulUpdateCheckUtc is { } last)
        {
            delay = last + UpdateCheckInterval - DateTimeOffset.UtcNow;
        }

        _updateTimer.Interval = (int)Math.Clamp(
            delay.TotalMilliseconds, 1d, UpdateCheckInterval.TotalMilliseconds);
    }

    private void RestoreUpdateCheckCache()
    {
        try
        {
            StorageMigration.EnsureCache(AppPaths.Storage);
            if (!File.Exists(UpdateCachePath))
            {
                return;
            }

            var cache = JsonSerializer.Deserialize<UpdateCheckCache>(
                File.ReadAllText(UpdateCachePath));
            if (cache is null || cache.Result is null ||
                cache.CheckedAtUtc > DateTimeOffset.UtcNow)
            {
                return;
            }

            _lastSuccessfulUpdateCheckUtc = cache.CheckedAtUtc;

            var installed = Version.Parse(AppInfo.Version);
            var availability = cache.Result.LatestVersion is { } latest
                ? latest > installed
                    ? UpdateAvailability.NewVersionAvailable
                    : UpdateAvailability.UpToDate
                : UpdateAvailability.NoPublishedRelease;

            UpdateAvailableNotice(cache.Result with
            {
                InstalledVersion = installed,
                Availability = availability
            });
        }
        catch (Exception ex)
        {
            _logger.Write($"Could not read update check cache: {ex}", "UPDATE");
        }
    }

    private void RememberSuccessfulUpdateCheck(UpdateCheckResult result)
    {
        var now = DateTimeOffset.UtcNow;
        _lastSuccessfulUpdateCheckUtc = now;

        try
        {
            StorageMigration.EnsureCache(AppPaths.Storage);
            File.WriteAllText(
                UpdateCachePath,
                JsonSerializer.Serialize(new UpdateCheckCache(now, result)));
        }
        catch (Exception ex)
        {
            _logger.Write($"Could not save update check cache: {ex}", "UPDATE");
        }

        if (_updateTimer.Enabled)
        {
            ScheduleNextUpdateCheck();
        }
    }

    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (_updateCheckInProgress || IsDisposed || Disposing ||
            !IsAutomaticUpdateCheckDue())
        {
            return;
        }

        _updateCheckInProgress = true;
        _checkUpdatesItem.Enabled = false;
        var cancellationToken = _updateCancellation.Token;

        try
        {
            var result = await UpdateChecker.CheckAsync(cancellationToken);

            if (!cancellationToken.IsCancellationRequested && !IsDisposed && !Disposing)
            {
                RememberSuccessfulUpdateCheck(result);
                UpdateAvailableNotice(result);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The application is closing.
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                _logger.Write($"Background update check failed: {ex}", "UPDATE");
            }
        }
        finally
        {
            _updateCheckInProgress = false;
            if (!cancellationToken.IsCancellationRequested && !IsDisposed && !Disposing)
            {
                _checkUpdatesItem.Enabled = true;
            }
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_updateCheckInProgress)
        {
            return;
        }

        _updateCheckInProgress = true;
        _checkUpdatesItem.Enabled = false;
        var cancellationToken = _updateCancellation.Token;
        var previousStatus = _status.Text;
        _status.Text = "Checking for updates...";

        try
        {
            var result = await UpdateChecker.CheckAsync(cancellationToken);

            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing)
            {
                return;
            }

            RememberSuccessfulUpdateCheck(result);
            UpdateAvailableNotice(result);

            switch (result.Availability)
            {
                case UpdateAvailability.NoPublishedRelease:
                    AppMessageBox.Show(
                        this,
                        "There is no published Media M8 release yet." +
                        Environment.NewLine +
                        Environment.NewLine +
                        $"Installed version: {result.InstalledVersion}",
                        "No published release yet",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    break;

                case UpdateAvailability.UpToDate:
                    AppMessageBox.Show(
                        this,
                        $"Media M8 {result.InstalledVersion} is up to date." +
                        Environment.NewLine +
                        Environment.NewLine +
                        $"Latest stable release: {result.LatestVersion}",
                        "Media M8 is up to date",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    break;

                case UpdateAvailability.NewVersionAvailable:
                    if (result.LatestVersion is null ||
                        string.IsNullOrWhiteSpace(result.ReleaseUrl))
                    {
                        throw new InvalidOperationException(
                            "The update result did not contain release details.");
                    }

                    await ShowAvailableUpdateAsync(result);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The application is closing.
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing)
            {
                return;
            }

            _logger.Write(
                $"Update check failed: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not check for updates." +
                Environment.NewLine +
                Environment.NewLine +
                "Check your internet connection and try again.",
                "Update check failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _updateCheckInProgress = false;
            if (!cancellationToken.IsCancellationRequested && !IsDisposed && !Disposing)
            {
                _checkUpdatesItem.Enabled = true;
                if (_status.Text == "Checking for updates...")
                {
                    _status.Text = previousStatus;
                }
            }
        }
    }

    private async Task ShowAvailableUpdateAsync(UpdateCheckResult result)
    {
        if (_applicationUpdateInProgress || _bulkAdding ||
            result.LatestVersion is not { } version ||
            string.IsNullOrWhiteSpace(result.ReleaseUrl))
        {
            return;
        }

        if (!UpdateResultDialog.ShowNewVersion(
            this, result.InstalledVersion, version, result.ReleaseUrl))
        {
            return;
        }

        if (_isBusy || _queueWorkerRunning || _bulkAdding ||
            (_downloadQueue.PendingCount > 0 && !_downloadQueue.IsPaused) ||
            !_queueSaved)
        {
            AppMessageBox.Show(this,
                "Finish active downloads and pause any waiting queue before updating Media M8. Queue changes must be saved first.",
                "Update unavailable", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _queueWindow?.Close();
        _historyWindow?.Close();
        var previousStatus = _status.Text;
        _applicationUpdateInProgress = true;
        SetUiBusy(true);
        _btnPaste.Enabled = false;
        _mainMenu.Enabled = false;
        _status.Text = "Downloading and verifying update...";
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.MarqueeAnimationSpeed = 30;
        PreparedApplicationUpdate? update = null;
        var handedOff = false;

        try
        {
            update = await ApplicationUpdater.DownloadAsync(version, _updateCancellation.Token);
            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Value = 100;
            _status.Text = "Update downloaded and verified.";

            var message = AppPaths.IsPortable
                ? $"Media M8 {version} is ready. Close Media M8, apply the update and restart? Your tools, logs, settings and saved queue will be kept."
                : $"Media M8 {version} is ready. Close Media M8 and open the Windows installer? Follow the installer to complete the update. Your saved queue will be kept.";
            if (AppMessageBox.Show(this, message, "Update ready",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
            {
                return;
            }

            ApplicationUpdater.Launch(update);
            handedOff = true;
        }
        catch (Exception ex)
        {
            _logger.Write($"Application update failed: {ex}", "UPDATE");
            AppMessageBox.Show(this,
                "Media M8 could not prepare the update. Your existing application has not been replaced. Try again later or open the release page.\n\n" + ex.Message,
                "Update failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (update is not null)
            {
                update.Workspace.Dispose();
                if (!handedOff)
                    ApplicationUpdater.Cleanup(update.Directory);
            }
            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Value = 0;
            _applicationUpdateInProgress = false;
            SetUiBusy(false);
            _btnPaste.Enabled = true;
            _mainMenu.Enabled = true;
            _status.Text = previousStatus;
        }

        if (handedOff)
        {
            // The update flow has its own explicit confirmation and requires an idle worker and a saved, paused waiting queue.
            _exitRequested = true;
            Close();
        }
    }

    private void OpenHelp()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = HelpUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not open Media M8 Help: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not open the Help page.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OpenDownloadFolder()
    {
        OpenDownloadFolder(_txtFolder.Text.Trim());
    }

    private void OpenDownloadFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            AppMessageBox.Show(
                this,
                "Choose a download folder first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not open download folder: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not open the download folder.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void CleanUpOldLogs()
    {
        const string caption = "Clean up old logs";
        try
        {
            var plan = SessionLogCleanup.Preview(AppPaths.LogsDirectory, _logger.LogFilePath, DateTime.UtcNow);
            var inspection = plan.InspectionFailures.Count == 0 ? string.Empty :
                "\n\nCould not inspect:\n" + string.Join("\n", plan.InspectionFailures);
            var summary = $"Folder: {plan.Directory}\n\n" +
                $"Recognized session logs last modified more than {SessionLogCleanup.RetentionDays} days ago (before {plan.CutoffUtc:yyyy-MM-dd HH:mm:ss} UTC).\n\n" +
                $"{plan.Candidates.Count} candidate(s). {plan.NotSelected} other entry/entries not selected. " +
                $"{plan.InspectionFailures.Count} inspection failure(s).\n" +
                "The current session, active or locked files, changed files, links and unrelated entries will be kept.";
            if (plan.Candidates.Count == 0)
            {
                AppMessageBox.Show(this, summary + inspection, caption, MessageBoxButtons.OK,
                    plan.InspectionFailures.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                return;
            }

            if (AppMessageBox.Show(this, summary + "\n\nPermanently remove eligible candidates?" + inspection,
                    caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            var result = SessionLogCleanup.Execute(plan);
            var details = result.Details.Count == 0 ? string.Empty : "\n\n" + string.Join("\n", result.Details);
            AppMessageBox.Show(this,
                $"Removed: {result.Removed}\nSkipped: {result.Skipped}\nFailed: {result.Failed}\n" +
                $"Not selected: {plan.NotSelected}\nInspection failures: {plan.InspectionFailures.Count}" +
                details + inspection, caption, MessageBoxButtons.OK,
                result.Failed > 0 || plan.InspectionFailures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppMessageBox.Show(this, "Log cleanup could not proceed.\n\n" + ex.Message,
                caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenLogsFolder()
    {
        var logsFolder = AppPaths.LogsDirectory;

        try
        {
            Directory.CreateDirectory(logsFolder);
            Process.Start(new ProcessStartInfo
            {
                FileName = logsFolder,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not open logs folder: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not open the logs folder.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static Label NewLabel(string text, int x, int y)
    {
        return new Label
        {
            Text = text,
            Location = new Point(x, y),
            AutoSize = true
        };
    }

    private static GroupBox NewGroupBox(
        string text,
        int x,
        int y,
        int width,
        int height)
    {
        return new GroupBox
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, height)
        };
    }

    private void RefreshClipboardHint()
    {
        // Only inspect on foreground activation (and the initial ready state).
        // Never poll, remember clipboard text, or modify the link field here.
        var canAccept = Visible && Enabled && Form.ActiveForm == this &&
            WindowState != FormWindowState.Minimized &&
            !_isBusy && !_setupInProgress && !_applicationUpdateInProgress &&
            !_exitRequested && !_exitPromptOpen && _txtUrl.Enabled && _btnPaste.Enabled;
        _clipboardHint.Visible = ClipboardLinkDetection.ShouldOffer(
            _txtUrl.Text, canAccept, () => Clipboard.GetText(TextDataFormat.UnicodeText));
    }

    private void PasteLinkFromClipboard()
    {
        try
        {
            if (!Clipboard.ContainsText())
            {
                AppMessageBox.Show(
                    this,
                    "The clipboard does not contain text to paste.",
                    AppInfo.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            var text = Clipboard.GetText().Trim();

            if (string.IsNullOrWhiteSpace(text))
            {
                AppMessageBox.Show(
                    this,
                    "The clipboard does not contain text to paste.",
                    AppInfo.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            _txtUrl.Text = text;
            _txtUrl.Focus();
            _txtUrl.SelectionStart = _txtUrl.TextLength;
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not read text from the clipboard: {ex}",
                "ERROR");

            AppMessageBox.Show(
                this,
                "Media M8 could not paste from the clipboard. Try copying the link again.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private async void UrlTextBox_TextChanged(object? sender, EventArgs e)
    {
        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = new CancellationTokenSource();

        var cancellation = _previewCancellation;
        ClearMediaPreview();

        var url = _txtUrl.Text.Trim();

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp &&
             parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            await Task.Delay(500, cancellation.Token);

            var toolsDirectory = AppPaths.ToolsDirectory;
            using var toolUse = RuntimeToolUse.Open(toolsDirectory, exclusive: false);
            var runtimeTools = RuntimeToolManager.GetToolPaths(toolsDirectory);

            if (runtimeTools.YtDlp is null || runtimeTools.Deno is null)
            {
                _previewTitle.Text = "Preview will be available after first setup.";
                _previewInfo.Text = string.Empty;
                return;
            }

            _previewTitle.Text = "Checking link...";
            _previewInfo.Text = string.Empty;

            var preview = await MediaPreviewLoader.LoadAsync(
                runtimeTools.YtDlp,
                url,
                _chkPlaylist.Checked,
                IsYouTubeUrl(url),
                runtimeTools.Deno,
                cancellation.Token,
                ex => { try { _logger.Write($"Preview stop failed: {ex}", "PREVIEW"); } catch { } });
            toolUse.Dispose(); // The preview subprocess has exited; thumbnail loading needs no tools.

            if (cancellation.IsCancellationRequested ||
                !ReferenceEquals(_previewCancellation, cancellation))
            {
                return;
            }

            ShowMediaPreview(preview);
            await LoadPreviewThumbnailAsync(
                preview.ThumbnailUrl,
                cancellation);
        }
        catch (OperationCanceledException)
        {
            // URL changed while the preview was loading.
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested &&
                ReferenceEquals(_previewCancellation, cancellation))
            {
                _previewTitle.Text = "Preview unavailable for this link.";
                _previewInfo.Text = string.Empty;
                _logger.Write($"Preview failed: {ex}", "PREVIEW");
            }
        }
    }

    private void ClearMediaPreview()
    {
        _previewTitle.Text = string.Empty;
        _previewInfo.Text = string.Empty;

        var oldImage = _previewThumbnail.Image;
        _previewThumbnail.Image = null;
        _previewThumbnail.Visible = false;
        oldImage?.Dispose();
        SetPreviewTextLayout(thumbnailVisible: false);
    }

    private void ShowMediaPreview(MediaPreviewInfo preview)
    {
        _previewTitle.Text = preview.Title;

        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(preview.Uploader))
        {
            parts.Add(preview.Uploader);
        }

        if (preview.IsPlaylist)
        {
            parts.Add(preview.PlaylistCount is > 0
                ? $"{preview.PlaylistCount} items"
                : "Playlist");
        }
        else if (preview.Duration is not null)
        {
            parts.Add(FormatDuration(preview.Duration.Value));
        }

        _previewInfo.Text = string.Join(" · ", parts);
    }

    private async Task LoadPreviewThumbnailAsync(
        string? thumbnailUrl,
        CancellationTokenSource cancellation)
    {
        if (string.IsNullOrWhiteSpace(thumbnailUrl) ||
            cancellation.IsCancellationRequested ||
            !ReferenceEquals(_previewCancellation, cancellation))
        {
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                thumbnailUrl);
            request.Headers.UserAgent.ParseAdd(
                $"{AppInfo.Name.Replace(" ", string.Empty)}/{AppInfo.Version}");

            using var response = await ThumbnailHttpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellation.Token);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(
                cancellation.Token);
            using var sourceImage = Image.FromStream(stream);
            var thumbnailImage = new Bitmap(sourceImage);

            if (cancellation.IsCancellationRequested ||
                !ReferenceEquals(_previewCancellation, cancellation))
            {
                thumbnailImage.Dispose();
                return;
            }

            var oldImage = _previewThumbnail.Image;
            _previewThumbnail.Image = thumbnailImage;
            _previewThumbnail.Visible = true;
            SetPreviewTextLayout(thumbnailVisible: true);
            oldImage?.Dispose();
        }
        catch (OperationCanceledException)
        {
            // URL changed while the thumbnail was loading.
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Preview thumbnail unavailable: {ex.Message}",
                "PREVIEW");
        }
    }

    private void SetPreviewTextLayout(bool thumbnailVisible)
    {
        if (thumbnailVisible)
        {
            _previewTitle.Location = WindowLayout.Point(_previewGroup, 100, 18);
            _previewTitle.Size = new Size(
                Math.Max(1, _previewGroup.ClientSize.Width - WindowLayout.Pixels(_previewGroup, 115)),
                WindowLayout.Pixels(_previewGroup, 20));
            _previewInfo.Location = WindowLayout.Point(_previewGroup, 100, 38);
            _previewInfo.Size = new Size(
                _previewTitle.Width, WindowLayout.Pixels(_previewGroup, 18));
        }
        else
        {
            _previewTitle.Location = WindowLayout.Point(_previewGroup, 15, 18);
            _previewTitle.Size = new Size(
                Math.Max(1, _previewGroup.ClientSize.Width - WindowLayout.Pixels(_previewGroup, 30)),
                WindowLayout.Pixels(_previewGroup, 20));
            _previewInfo.Location = WindowLayout.Point(_previewGroup, 15, 38);
            _previewInfo.Size = new Size(
                _previewTitle.Width, WindowLayout.Pixels(_previewGroup, 18));
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss")
            : duration.ToString(@"m\:ss");
    }

    private void BrowseButton_Click(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder where Media M8 should save downloads."
        };

        if (Directory.Exists(_txtFolder.Text))
        {
            dialog.SelectedPath = _txtFolder.Text;
        }

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtFolder.Text = dialog.SelectedPath;
        }
    }

    private void StopButton_Click(object? sender, EventArgs e)
    {
        if (_itemCancellation is null || _stopRequested)
        {
            return;
        }

        _stopRequested = true;
        _btnStop.Enabled = false;
        _status.Text = "Stopping download...";
        _logger.Write("User requested download stop.", "UI");

        _itemCancellation.Cancel();

        try
        {
            if (_downloadProcess is { HasExited: false })
            {
                _downloadProcess.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not stop the active download process: {ex.Message}",
                "ERROR");
        }
    }

    private async void DownloadButton_Click(object? sender, EventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        var url = _txtUrl.Text.Trim();
        var folder = _txtFolder.Text.Trim();

        if (string.IsNullOrWhiteSpace(url))
        {
            AppMessageBox.Show(
                this,
                "Paste a link first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp &&
             parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            AppMessageBox.Show(
                this,
                "That link doesn't look valid. Paste a web link and try again.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            AppMessageBox.Show(
                this,
                "Choose an output folder first.",
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        try
        {
            DestinationFolder.Validate(folder, createIfMissing: true);
        }
        catch (DestinationFolderException ex)
        {
            var failure = FriendlyDownloadFailure.From(ex);
            _logger.Write($"Destination validation failed: {ex}", "ERROR");
            FriendlyErrorDialog.Show(this, failure, ex.ToString(), _logger.LogFilePath);
            return;
        }

        if (!_queueWorkerRunning && !await EnsureFirstRunSetupAsync())
        {
            return;
        }

        var displayName = GetCurrentQueueDisplayName(url);
        var request = new DownloadRequest(
            url,
            displayName,
            folder,
            _chkPlaylist.Checked,
            _chkArchive.Checked,
            _chkOpenFolder.Checked,
            _radioMp3.Checked,
            _cmbAudioQuality.SelectedItem?.ToString() ?? "Best (VBR 0)",
            _cmbVideoQuality.SelectedItem?.ToString() ?? "480p");

        var queueItem = _downloadQueue.TryEnqueue(request,
            duplicate => QueueDuplicateDialog.Confirm(this, duplicate));
        if (queueItem is null)
        {
            return;
        }

        var wasRunning = _queueWorkerRunning;

        if (!wasRunning)
        {
            _txtLog.Text = DiagnosticPrivacy.SharingNotice + Environment.NewLine;
        }

        AddUiLog(
            $"Queued #{queueItem.Id}: {request.DisplayName}");
        AddUiLog(
            $"Queue state: {_downloadQueue.PendingCount} waiting.");

        _txtUrl.Clear();

        if (wasRunning)
        {
            _status.Text =
                $"Added to queue · {_downloadQueue.PendingCount} waiting.";
        }

        UpdateQueueButtonText();

        if (!_queueWorkerRunning &&
            !_downloadQueue.IsPaused)
        {
            await ProcessDownloadQueueAsync();
        }
        else if (_downloadQueue.IsPaused)
        {
            _status.Text =
                $"Queue paused · {_downloadQueue.PendingCount} waiting.";
        }
    }

    private async Task AddMultipleLinksAsync()
    {
        if (_isBusy || _bulkAdding || _exitRequested)
            return;

        var folder = _txtFolder.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder))
        {
            AppMessageBox.Show(this, "Choose an output folder first.",
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Capture the settings once; the user's existing single-link input,
        // preview and selected options are not changed by this workflow.
        var settings = new DownloadRequest(
            string.Empty, string.Empty, folder,
            _chkPlaylist.Checked, _chkArchive.Checked, _chkOpenFolder.Checked,
            _radioMp3.Checked,
            _cmbAudioQuality.SelectedItem?.ToString() ?? "Best (VBR 0)",
            _cmbVideoQuality.SelectedItem?.ToString() ?? "480p");

        BulkLinkInput input;
        using (var dialog = new BulkLinkDialog(settings))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK || !dialog.Input.CanAdd || _isBusy || _exitRequested)
                return;
            input = dialog.Input;
        }

        try
        {
            DestinationFolder.Validate(settings.Folder, createIfMissing: true);
        }
        catch (DestinationFolderException ex)
        {
            var failure = FriendlyDownloadFailure.From(ex);
            _logger.Write($"Destination validation failed: {ex}", "ERROR");
            FriendlyErrorDialog.Show(this, failure, ex.ToString(), _logger.LogFilePath);
            return;
        }

        if (!_queueWorkerRunning && !await EnsureFirstRunSetupAsync())
            return;
        if (_exitRequested || IsDisposed || Disposing)
            return;

        var wasRunning = _queueWorkerRunning;
        var acceptedCount = 0;
        _bulkAdding = true;
        try
        {
            // Modal duplicate prompts pump the UI message loop. Let the active
            // item finish, but hold the next-item boundary until the entire
            // batch is reviewed. Do not change the user's queue pause state.
            var result = BulkLinkQueue.Add(_downloadQueue, input, settings,
                (duplicate, index) => QueueDuplicateDialog.Confirm(this, duplicate,
                    $"Link {index} of {input.Links.Count}:\n{duplicate.Request.Url}\n\n"));
            acceptedCount = result.Accepted.Count;

            if (acceptedCount > 0)
            {
                if (!wasRunning)
                    _txtLog.Text = DiagnosticPrivacy.SharingNotice + Environment.NewLine;

                foreach (var item in result.Accepted)
                    AddUiLog($"Queued #{item.Id}: {item.Request.DisplayName}");
            }

            var summary = $"{acceptedCount} added to queue · {result.Declined} duplicate(s) declined.";
            AddUiLog(summary);
            UpdateQueueButtonText();
            if (!_exitRequested && !IsDisposed && !Disposing)
                AppMessageBox.Show(this, summary, "Add multiple links",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            _bulkAdding = false;
        }

        if (_exitRequested || IsDisposed || Disposing)
            return;
        if (_downloadQueue.IsPaused)
        {
            if (!_queueWorkerRunning)
                _status.Text = $"Queue paused · {_downloadQueue.PendingCount} waiting.";
        }
        else if (!_queueWorkerRunning && (acceptedCount > 0 || wasRunning) &&
                 _downloadQueue.PendingCount > 0)
            await ProcessDownloadQueueAsync();
    }

    private string GetCurrentQueueDisplayName(string url)
    {
        var previewTitle = _previewTitle.Text.Trim();

        if (!string.IsNullOrWhiteSpace(previewTitle) &&
            !previewTitle.Equals(
                "Checking link...",
                StringComparison.OrdinalIgnoreCase) &&
            !previewTitle.StartsWith(
                "Preview ",
                StringComparison.OrdinalIgnoreCase))
        {
            return previewTitle;
        }

        return url;
    }

    private async Task ProcessDownloadQueueAsync()
    {
        if (_queueWorkerRunning || _exitRequested || _bulkAdding)
        {
            return;
        }

        if (_downloadQueue.IsPaused)
        {
            UpdateQueueButtonText();
            _status.Text =
                $"Queue paused · {_downloadQueue.PendingCount} waiting.";
            return;
        }

        _queueWorkerRunning = true;
        _completedFolder = null;
        _btnOpenCompletedFolder.Visible = false;
        UpdateQueueButtonText();

        var completed = 0;
        var mixed = 0;
        var skipped = 0;
        var failed = 0;
        var stopped = 0;

        try
        {
            while (!_exitRequested && !_bulkAdding && !_downloadQueue.IsPaused &&
                   _downloadQueue.GetNextPending() is { } queueItem)
            {
                _activeQueueItem = queueItem;
                _downloadQueue.SetState(
                    queueItem,
                    DownloadQueueState.Downloading);

                AddUiLog(string.Empty);
                AddUiLog(
                    $"Starting queued item #{queueItem.Id}: " +
                    queueItem.Request.DisplayName);

                var outcome = await ProcessQueueItemAsync(queueItem.Request);
                var state = outcome.State;

                _downloadQueue.SetState(queueItem, state, outcome.Detail);
                RecordHistory(queueItem);

                switch (state)
                {
                    case DownloadQueueState.Completed:
                        completed++;
                        _completedFolder = queueItem.Request.Folder;
                        break;
                    case DownloadQueueState.CompletedWithSkips:
                        mixed++;
                        _completedFolder = queueItem.Request.Folder;
                        break;
                    case DownloadQueueState.Skipped:
                        skipped++;
                        break;
                    case DownloadQueueState.Failed:
                        failed++;
                        break;
                    case DownloadQueueState.Stopped:
                        stopped++;
                        break;
                }

                AddUiLog(
                    $"Queue item #{queueItem.Id}: {outcome.Detail}.");

                if (_downloadQueue.PendingCount > 0)
                {
                    AddUiLog(
                        $"Queue state: {_downloadQueue.PendingCount} waiting.");
                }
            }
        }
        finally
        {
            _activeQueueItem = null;
            _queueWorkerRunning = false;
            UpdateQueueButtonText();

            _btnOpenCompletedFolder.Visible = _completedFolder is not null;

            AddUiLog(string.Empty);

            if (_exitRequested)
            {
                // Finish the worker and its process cleanup before closing.
                _status.Text = "Closing Media M8...";
                BeginInvoke((Action)Close);
            }
            else if (_bulkAdding && _downloadQueue.PendingCount > 0)
            {
                _status.Text = "Adding links to queue...";
            }
            else if (_downloadQueue.IsPaused &&
                _downloadQueue.PendingCount > 0)
            {
                AddUiLog(
                    $"Queue paused: {_downloadQueue.PendingCount} waiting.");
                _status.Text =
                    $"Queue paused · {_downloadQueue.PendingCount} waiting.";
            }
            else
            {
                AddUiLog(
                    $"Queue finished: {completed} completed, {mixed} with skips, " +
                    $"{skipped} skipped, {failed} failed, {stopped} stopped.");
                if (completed + mixed + skipped + failed + stopped > 1)
                {
                    var results = new List<string>();
                    if (completed > 0) results.Add($"{completed} completed");
                    if (mixed > 0) results.Add($"{mixed} with skips");
                    if (skipped > 0) results.Add($"{skipped} skipped");
                    if (failed > 0) results.Add($"{failed} failed");
                    if (stopped > 0) results.Add($"{stopped} stopped");

                    _status.Text = $"Queue finished · {string.Join(", ", results)}.";
                }
            }
        }
    }

    private async Task<QueueItemOutcome> ProcessQueueItemAsync(
        DownloadRequest request)
    {
        var toolsDirectory = AppPaths.ToolsDirectory;
        var runtimeTools = RuntimeToolManager.GetToolPaths(
            toolsDirectory);
        var missingTools = RuntimeToolManager.GetMissingTools(
            runtimeTools);

        _logger.Write(
            "Runtime detection: " +
            $"yt-dlp={runtimeTools.YtDlp ?? string.Empty}; " +
            $"ffmpeg={runtimeTools.FFmpeg ?? string.Empty}; " +
            $"ffprobe={runtimeTools.FFprobe ?? string.Empty}; " +
            $"deno={runtimeTools.Deno ?? string.Empty}");

        _logger.Write(
            "Missing runtime tools: " +
            (missingTools.Count == 0
                ? "none"
                : string.Join(", ", missingTools)));

        if (missingTools.Count > 0)
        {
            if (!await EnsureFirstRunSetupAsync())
            {
                return new QueueItemOutcome(DownloadQueueState.Failed, "Download failed");
            }

        }

        FileStream toolUse;
        try
        {
            toolUse = RuntimeToolUse.Open(toolsDirectory, exclusive: false);
        }
        catch (Exception ex)
        {
            _logger.Write($"Download tools unavailable: {ex}", "ERROR");
            _status.Text = "Download tools unavailable.";
            AppMessageBox.Show(this, ex.Message, "Download tools unavailable",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return new QueueItemOutcome(DownloadQueueState.Failed, "Download tools unavailable");
        }
        using var toolUseLease = toolUse;
        // Resolve paths again under the lease, after any setup has completed.
        runtimeTools = RuntimeToolManager.GetToolPaths(toolsDirectory);
        if (runtimeTools.YtDlp is null ||
            runtimeTools.FFmpeg is null ||
            runtimeTools.FFprobe is null ||
            runtimeTools.Deno is null)
        {
            _status.Text = "Required tools are missing.";
            return new QueueItemOutcome(DownloadQueueState.Failed, "Download failed");
        }

        AddUiLog($"Output folder: {request.Folder}");
        AddUiLog(
            "Mode: " +
            (request.DownloadAsMp3
                ? $"MP3 - {request.AudioQuality}"
                : $"Video - {request.VideoQuality}"));
        AddUiLog(
            $"Playlist: {(request.DownloadPlaylist ? "yes" : "no")}");
        AddUiLog(
            "Open folder when finished: " +
            (request.OpenFolderWhenFinished ? "yes" : "no"));
        AddUiLog(string.Empty);

        _stopRequested = false;
        using var itemCancellation = new CancellationTokenSource();
        _itemCancellation = itemCancellation;
        var cancellationToken = itemCancellation.Token;

        SetDownloadProgress(new DownloadProgressSnapshot(
            DownloadPhase.Preparing,
            null,
            null,
            null,
            null,
            null,
            "preparing"));

        if (request.DownloadPlaylist)
        {
            _status.Text = "Preparing playlist...";
            SetStopAvailable(true);
        }

        try
        {
            // A queued destination may have disappeared or lost write access.
            DestinationFolder.Validate(request.Folder, createIfMissing: false);
            var plan = await DownloadPlanner.PrepareAsync(
                runtimeTools.YtDlp,
                request.Url,
                request.DownloadPlaylist,
                IsYouTubeUrl(request.Url),
                runtimeTools.Deno,
                _logger,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (plan.IsPlaylist)
            {
                AddUiLog(
                    $"Playlist prepared: {plan.Items.Count} items.");
                AddUiLog(string.Empty);
            }

            var itemResults = new DownloadItemResults();
            foreach (var item in plan.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var output = OutputWorkspace.Create(request.Folder, AddUiLog);
                using var archive = DownloadArchiveTransaction.Open(output, request, AppPaths.Storage);
                var arguments = BuildYtDlpArguments(
                    output,
                    request,
                    item.Url,
                    runtimeTools,
                    plan.IsPlaylist
                        ? item.Index
                        : null);

                var result = await DownloadNetworkRecovery.RunAsync(
                    async () =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        DestinationFolder.Validate(request.Folder, createIfMissing: false);
                        output.PrepareAttempt();
                        archive?.VerifyUnchanged();
                        SetPreparingItem(item.Index, item.Total);
                        return await RunDownloadAsync(
                            runtimeTools.YtDlp,
                            arguments,
                            request.SkipPreviouslyDownloaded);
                    },
                    Task.Delay,
                    failure =>
                    {
                        SetStopAvailable(true);
                        _status.Text = "Connection interrupted · retrying in 5 seconds...";
                        AddUiLog($"Item {item.Index}: temporary network failure. One recovery attempt in 5 seconds.");
                        AddUiLog(failure.TechnicalDetails);
                    },
                    cancellationToken);

                if (_stopRequested)
                {
                    throw new OperationCanceledException(
                        "The download was stopped by the user.");
                }

                if (result.ExitCode != 0)
                {
                    throw new DownloadFailureException(
                        "The download process failed.",
                        $"yt-dlp exited with code {result.ExitCode}." +
                        Environment.NewLine +
                        result.TechnicalDetails,
                        diagnosis: result.Diagnosis);
                }

                if (result.ArchiveOnly)
                {
                    output.VerifySkip();
                    archive?.VerifyUnchanged();
                    AddUiLog($"Item {item.Index}: Skipped — already downloaded.");
                }
                else
                {
                    _status.Text = "Verifying final media...";
                    var finalPath = output.ReadFinalPath(request.DownloadAsMp3);
                    await output.VerifyMediaAsync(runtimeTools.FFprobe, finalPath,
                        request.DownloadAsMp3, cancellationToken);
                    archive?.VerifyNewRecord();
                    cancellationToken.ThrowIfCancellationRequested();
                    DestinationFolder.Validate(request.Folder, createIfMissing: false);
                    _status.Text = "Delivering final media...";
                    var delivered = output.Publish(finalPath, request.DownloadAsMp3, cancellationToken);
                    // Once delivered, finish recording the item even if STOP is requested.
                    archive?.Commit(delivered);
                    AddUiLog("Delivered: " + delivered);
                }
                itemResults.Record(result.ArchiveOnly, result.ArchiveSkipCount);
                output.Finish();
            }

            if (itemResults.State == DownloadQueueState.Skipped)
            {
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.MarqueeAnimationSpeed = 0;
                _progressBar.Value = 0;
                _status.Text = itemResults.Detail + ".";
                AddUiLog(_status.Text);
                return new QueueItemOutcome(itemResults.State, itemResults.Detail);
            }

            SetDownloadProgress(new DownloadProgressSnapshot(
                DownloadPhase.Completed,
                100d,
                _currentProgress.DownloadedBytes,
                _currentProgress.TotalBytes,
                null,
                0,
                "completed"));

            AddUiLog(string.Empty);
            _status.Text = itemResults.State == DownloadQueueState.CompletedWithSkips
                ? itemResults.Detail + "."
                : "Download completed.";
            AddUiLog(itemResults.State == DownloadQueueState.CompletedWithSkips
                ? _status.Text
                : "Done.");

            if (request.OpenFolderWhenFinished &&
                Directory.Exists(request.Folder))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = request.Folder,
                    UseShellExecute = true
                });
            }

            return new QueueItemOutcome(itemResults.State, itemResults.Detail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _stopRequested)
        {
            AddUiLog(string.Empty);
            AddUiLog("Download stopped.");
            _logger.Write(
                "Download stopped by user.",
                "UI");

            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Value = 0;
            _status.Text = "Download stopped.";

            return new QueueItemOutcome(DownloadQueueState.Stopped, "Stopped by user");
        }
        catch (Exception ex)
        {
            AddUiLog(string.Empty);

            var failure = FriendlyDownloadFailure.From(ex);
            var technicalDetails =
                ex is DownloadFailureException downloadFailure
                    ? downloadFailure.TechnicalDetails
                    : ex.ToString();

            AddUiLog(failure.Message);
            _logger.Write(
                $"Download failed: {ex}",
                "ERROR");

            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Value = 0;
            _status.Text = failure.Status;

            if (!_exitRequested)
            {
                FriendlyErrorDialog.Show(
                    this,
                    failure,
                    technicalDetails,
                    _logger.LogFilePath);
            }

            return new QueueItemOutcome(DownloadQueueState.Failed, failure.Status.TrimEnd('.'));
        }
        finally
        {
            SetStopAvailable(false);
            _downloadProcess?.Dispose();
            _downloadProcess = null;
            _itemCancellation = null;
            _stopRequested = false;
        }
    }

    private List<string> BuildYtDlpArguments(
        OutputWorkspace output,
        DownloadRequest request,
        string url,
        RuntimeToolPaths runtimeTools,
        int? playlistIndex)
    {
        var arguments = new List<string>
        {
            "--progress",
            "--newline",
            "--progress-delta",
            "0.5",
            "--progress-template",
            $"download:{DownloadProgressParser.Marker}download|%(progress)j",
            "--progress-template",
            $"postprocess:{DownloadProgressParser.Marker}postprocess|%(progress)j",
            "--no-quiet"
        };
        DownloadNetworkRecovery.AddNativeOptions(arguments);

        if (IsYouTubeUrl(url))
        {
            arguments.Add("--extractor-args");
            arguments.Add(
                "youtube:player_client=default,-web_embedded");
        }

        arguments.Add("--js-runtimes");
        arguments.Add("deno:" + runtimeTools.Deno);

        arguments.Add("--ffmpeg-location");
        arguments.Add(
            Path.GetDirectoryName(runtimeTools.FFmpeg)!);

        output.AddArguments(arguments, playlistIndex, request.SkipPreviouslyDownloaded);

        if (request.DownloadAsMp3)
        {
            arguments.Add("-f");
            arguments.Add("ba/b");
            arguments.Add("-x");
            arguments.Add("--audio-format");
            arguments.Add("mp3");
            arguments.Add("--audio-quality");
            arguments.Add(
                GetAudioQualityArgument(
                    request.AudioQuality));
        }
        else
        {
            arguments.Add("-f");
            arguments.Add(
                GetVideoFormatArgument(
                    request.VideoQuality));
            arguments.Add("--merge-output-format");
            arguments.Add("mkv");
        }

        arguments.Add(url);

        return arguments;
    }

    private static string GetAudioQualityArgument(
        string quality)
    {
        return quality switch
        {
            "320 kbps" => "320K",
            "256 kbps" => "256K",
            "192 kbps" => "192K",
            "128 kbps" => "128K",
            _ => "0"
        };
    }

    private static string GetVideoFormatArgument(
        string quality)
    {
        return quality switch
        {
            "480p" => "bv*[height<=480]+ba/b[height<=480]",
            "720p" => "bv*[height<=720]+ba/b[height<=720]",
            "1080p" => "bv*[height<=1080]+ba/b[height<=1080]",
            _ => "bv*+ba/b"
        };
    }

    private void UpdateQueueButtonText()
    {
        _btnDownload.Text =
            _queueWorkerRunning ||
            _downloadQueue.PendingCount > 0
                ? "ADD TO QUEUE"
                : "DOWNLOAD";
    }

    private async Task<DownloadProcessResult> RunDownloadAsync(
        string ytDlpPath,
        IReadOnlyList<string> arguments,
        bool archiveEnabled)
    {
        var recentOutput = new Queue<string>();
        var tracker = new ArchiveSkipTracker();
        var recoveryEvidence = new NetworkRecoveryEvidence();
        var failureEvidence = new DownloadFailureEvidence();
        var outputLock = new object();

        void CaptureOutput(string line, bool standardError)
        {
            lock (outputLock)
            {
                if (archiveEnabled) tracker.Observe(line);
                recoveryEvidence.Observe(line, standardError);
                failureEvidence.Observe(line, standardError);
                if (line.StartsWith(DownloadProgressParser.Marker, StringComparison.Ordinal))
                {
                    return;
                }

                recentOutput.Enqueue(line);

                while (recentOutput.Count > 30)
                {
                    recentOutput.Dequeue();
                }
            }
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = ytDlpPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                CaptureOutput(args.Data, standardError: false);
                HandleProcessOutput(args.Data);
            }
        };

        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                CaptureOutput(args.Data, standardError: true);
                HandleProcessOutput(args.Data);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start yt-dlp.");
        }

        _downloadProcess = process;
        SetStopAvailable(true);
        _logger.Write($"yt-dlp process started with id {process.Id}.");

        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await process.WaitForExitAsync();
            process.WaitForExit();

            _logger.Write($"yt-dlp process exited with code {process.ExitCode}.");

            lock (outputLock)
            {
                var technicalDetails = recentOutput.Count == 0
                    ? "No additional process output was captured."
                    : string.Join(Environment.NewLine, recentOutput);

                return new DownloadProcessResult(
                    process.ExitCode,
                    technicalDetails,
                    tracker.IsArchiveOnly(archiveEnabled, process.ExitCode),
                    archiveEnabled && process.ExitCode == 0 ? tracker.ArchiveSkipCount : 0,
                    process.ExitCode != 0 && recoveryEvidence.CanRetry && tracker.ArchiveSkipCount == 0,
                    process.ExitCode != 0 ? failureEvidence.Diagnosis : null);
            }
        }
        finally
        {
            // Each attempt owns its process; never retain a disposed process
            // while waiting for recovery or starting the next playlist item.
            _downloadProcess = null;
        }
    }

    private void SetStopAvailable(bool available)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        void Render()
        {
            _btnStop.Visible = true;
            _btnStop.Enabled = available && !_stopRequested;
            _btnStop.BringToFront();
        }

        if (InvokeRequired)
        {
            BeginInvoke((Action)Render);
        }
        else
        {
            Render();
        }
    }

    private void HandleProcessOutput(string line)
    {
        if (DownloadProgressParser.TryParse(line, out var snapshot) &&
            snapshot is not null)
        {
            SetDownloadProgress(snapshot);
            return;
        }

        AddUiLog(line);
    }

    private void SetPreparingItem(int playlistIndex, int playlistCount)
    {
        _currentItemIndex = playlistIndex;
        _currentItemCount = playlistCount;

        var snapshot = new DownloadProgressSnapshot(
            DownloadPhase.Preparing,
            null,
            null,
            null,
            null,
            null,
            "preparing");

        _currentProgress = snapshot;

        var itemText = playlistCount > 1
            ? $"item {playlistIndex} of {playlistCount}"
            : "single item";

        _logger.Write(
            $"phase=Preparing; status=preparing; {itemText}",
            "PROGRESS");

        if (IsDisposed || Disposing)
        {
            return;
        }

        void Render()
        {
            _progressBar.Style = ProgressBarStyle.Marquee;
            _progressBar.MarqueeAnimationSpeed = 30;
            _status.Text = playlistCount > 1
                ? $"Preparing item {playlistIndex} of {playlistCount}..."
                : "Preparing download...";
        }

        if (InvokeRequired)
        {
            BeginInvoke((Action)Render);
        }
        else
        {
            Render();
        }
    }

    private void SetDownloadProgress(DownloadProgressSnapshot snapshot)
    {
        _currentProgress = snapshot;

        _logger.Write(
            $"phase={snapshot.Phase}; " +
            $"status={snapshot.Status}; " +
            $"percentage={FormatNumber(snapshot.Percentage)}; " +
            $"downloaded_bytes={FormatNumber(snapshot.DownloadedBytes)}; " +
            $"total_bytes={FormatNumber(snapshot.TotalBytes)}; " +
            $"speed_bytes_per_second={FormatNumber(snapshot.SpeedBytesPerSecond)}; " +
            $"eta_seconds={FormatNumber(snapshot.EtaSeconds)}",
            "PROGRESS");

        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => RenderDownloadProgress(snapshot)));
            return;
        }

        RenderDownloadProgress(snapshot);
    }

    private void RenderDownloadProgress(DownloadProgressSnapshot snapshot)
    {
        switch (snapshot.Phase)
        {
            case DownloadPhase.Preparing:
                _progressBar.Style = ProgressBarStyle.Marquee;
                _progressBar.MarqueeAnimationSpeed = 30;
                _status.Text = "Preparing download...";
                break;

            case DownloadPhase.Downloading:
                if (snapshot.Percentage is not null)
                {
                    _progressBar.Style = ProgressBarStyle.Continuous;
                    _progressBar.MarqueeAnimationSpeed = 0;
                    _progressBar.Value = Math.Clamp(
                        (int)Math.Round(snapshot.Percentage.Value),
                        _progressBar.Minimum,
                        _progressBar.Maximum);
                }
                else
                {
                    _progressBar.Style = ProgressBarStyle.Marquee;
                    _progressBar.MarqueeAnimationSpeed = 30;
                }

                _status.Text = BuildDownloadStatusText(snapshot);
                break;

            case DownloadPhase.Processing:
                _progressBar.Style = ProgressBarStyle.Marquee;
                _progressBar.MarqueeAnimationSpeed = 30;
                _status.Text = _currentItemCount > 1
                    ? $"Processing item {_currentItemIndex} of {_currentItemCount}..."
                    : "Processing download...";
                break;

            case DownloadPhase.Completed:
                _progressBar.Style = ProgressBarStyle.Continuous;
                _progressBar.MarqueeAnimationSpeed = 0;
                _progressBar.Value = 100;
                _status.Text = "Download completed.";
                break;
        }
    }

    private string BuildDownloadStatusText(DownloadProgressSnapshot snapshot)
    {
        var heading = _currentItemCount > 1
            ? $"Downloading item {_currentItemIndex} of {_currentItemCount}"
            : "Downloading";

        var parts = new List<string> { heading };

        if (snapshot.Percentage is not null)
        {
            parts.Add($"{snapshot.Percentage.Value:0}%");
        }

        if (snapshot.SpeedBytesPerSecond is > 0)
        {
            parts.Add($"{FormatSpeed(snapshot.SpeedBytesPerSecond.Value)}");
        }

        if (snapshot.EtaSeconds is >= 0)
        {
            parts.Add($"about {FormatEta(snapshot.EtaSeconds.Value)} remaining");
        }

        return string.Join(" · ", parts);
    }

    private static string FormatSpeed(double bytesPerSecond)
    {
        const double kilo = 1024d;
        const double mega = kilo * 1024d;

        if (bytesPerSecond >= mega)
        {
            return $"{bytesPerSecond / mega:0.0} MB/s";
        }

        if (bytesPerSecond >= kilo)
        {
            return $"{bytesPerSecond / kilo:0} KB/s";
        }

        return $"{bytesPerSecond:0} B/s";
    }

    private static string FormatEta(int seconds)
    {
        if (seconds < 60)
        {
            return seconds <= 1 ? "1 second" : $"{seconds} seconds";
        }

        if (seconds < 3600)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(seconds / 60d));
            return minutes == 1 ? "1 minute" : $"{minutes} minutes";
        }

        var hours = Math.Max(1, (int)Math.Ceiling(seconds / 3600d));
        return hours == 1 ? "1 hour" : $"{hours} hours";
    }

    private static string FormatNumber<T>(T? value)
        where T : struct
    {
        return value?.ToString() ?? string.Empty;
    }

    private async Task<bool> EnsureFirstRunSetupAsync()
    {
        var toolsDirectory = AppPaths.ToolsDirectory;
        var missingTools = RuntimeToolManager.GetMissingTools(
            RuntimeToolManager.GetToolPaths(toolsDirectory));

        if (missingTools.Count == 0)
        {
            return true;
        }

        if (_setupInProgress)
        {
            return false;
        }

        if (!ShowInstallPrompt(missingTools))
        {
            _status.Text = "Setup needed. Click DOWNLOAD to try again.";
            return false;
        }

        _setupInProgress = true;
        SetUiBusy(true);
        _btnPaste.Enabled = false;
        _mainMenu.Enabled = false;
        _status.Text = "Setting up Media M8...";
        _progressBar.Style = ProgressBarStyle.Marquee;
        _progressBar.MarqueeAnimationSpeed = 30;

        AddUiLog("Installing required tools from official project releases...");

        try
        {
            var progress = new Progress<string>(AddUiLog);

            await RuntimeToolManager.InstallMissingToolsAsync(
                toolsDirectory,
                _logger,
                progress,
                CancellationToken.None);

            missingTools = RuntimeToolManager.GetMissingTools(
                RuntimeToolManager.GetToolPaths(toolsDirectory));

            if (missingTools.Count > 0)
            {
                throw new InvalidOperationException(
                    "One or more required tools are still unavailable: " +
                    string.Join(", ", missingTools));
            }

            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Value = 100;
            _status.Text = "Setup complete. Ready to download.";

            AppMessageBox.Show(
                this,
                "Media M8 is ready to use!" +
                Environment.NewLine +
                Environment.NewLine +
                "Click OK to start downloading music or videos.",
                "Setup complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            return true;
        }
        catch (Exception ex)
        {
            AddUiLog($"Tool installation failed: {ex.Message}");
            _logger.Write($"Tool installation failed: {ex}", "ERROR");
            _status.Text = "Setup failed. Click DOWNLOAD to try again.";

            AppMessageBox.Show(
                this,
                "Media M8 could not complete setup. " + ex.Message +
                Environment.NewLine + "More information is available under Details.",
                "Setup failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);

            return false;
        }
        finally
        {
            _progressBar.MarqueeAnimationSpeed = 0;
            _progressBar.Style = ProgressBarStyle.Continuous;
            _progressBar.Value = 0;
            _setupInProgress = false;
            SetUiBusy(false);
            _btnPaste.Enabled = true;
            _mainMenu.Enabled = true;
        }
    }

    private bool ShowInstallPrompt(IReadOnlyList<string> missingTools)
    {
        using var dialog = new Form
        {
            Text = "Set up Media M8",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(500, 255),
            Font = new Font("Segoe UI", 9f)
        };

        var heading = new Label
        {
            Location = new Point(20, 18),
            Size = new Size(460, 28),
            Font = new Font("Segoe UI", 11f, FontStyle.Bold),
            Text = "Get Media M8 ready to download"
        };
        dialog.Controls.Add(heading);

        var label = new Label
        {
            Location = new Point(20, 55),
            Size = new Size(460, 105),
            Text =
                "Media M8 needs a few supporting components before you can download music or videos." +
                Environment.NewLine +
                Environment.NewLine +
                "Click Set up to download and verify them automatically. You only need to do this once, unless components are removed." +
                Environment.NewLine +
                Environment.NewLine +
                "This requires an internet connection."
        };
        dialog.Controls.Add(label);

        var learnMoreLink = new LinkLabel
        {
            Location = new Point(20, 170),
            Size = new Size(100, 24),
            Text = "Learn more"
        };
        learnMoreLink.LinkClicked += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = HelpUrl + "#first-run-setup",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.Write(
                    $"Could not open first-run help: {ex}",
                    "ERROR");

                AppMessageBox.Show(
                    dialog,
                    "Media M8 could not open the Help page.",
                    AppInfo.Name,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };
        dialog.Controls.Add(learnMoreLink);

        var installButton = new Button
        {
            Text = "Set up",
            Location = new Point(310, 205),
            Size = new Size(80, 30),
            DialogResult = DialogResult.OK
        };
        dialog.Controls.Add(installButton);

        var cancelButton = new Button
        {
            Text = "Cancel",
            Location = new Point(400, 205),
            Size = new Size(80, 30),
            DialogResult = DialogResult.Cancel
        };
        dialog.Controls.Add(cancelButton);

        dialog.AcceptButton = installButton;
        dialog.CancelButton = cancelButton;

        _logger.Write(
            "First-run setup prompt shown. Missing components: " +
            string.Join(", ", missingTools),
            "INSTALLER");

        ThemeManager.Apply(dialog);

        WindowLayout.Prepare(dialog);
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    private static bool IsYouTubeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        return host == "youtu.be" ||
               host == "youtube.com" ||
               host.EndsWith(".youtube.com", StringComparison.Ordinal);
    }

    private void AddUiLog(string text)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => AddUiLog(text)));
            return;
        }

        _txtLog.AppendText(DiagnosticPrivacy.OmitWebAddresses(text) + Environment.NewLine);
        _txtLog.SelectionStart = _txtLog.TextLength;
        _txtLog.ScrollToCaret();

        try
        {
            _logger.Write(text, "UI");
        }
        catch
        {
            // Logging must never interrupt the application.
        }
    }

    private void SetUiBusy(bool busy)
    {
        _isBusy = busy;
        if (busy)
            _clipboardHint.Visible = false;

        _btnDownload.Enabled = !busy;
        _btnBrowse.Enabled = !busy;
        _txtUrl.Enabled = !busy;
        _txtFolder.Enabled = !busy;
        _radioMp3.Enabled = !busy;
        _radioVideo.Enabled = !busy;
        _chkPlaylist.Enabled = !busy;
        _chkArchive.Enabled = !busy;
        _chkOpenFolder.Enabled = !busy;

        UpdateQualityControls();
    }

    private void UpdateQualityControls()
    {
        _cmbVideoQuality.Enabled = !_isBusy && _radioVideo.Checked;
        _cmbAudioQuality.Enabled = !_isBusy && _radioMp3.Checked;
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if ((_setupInProgress || _applicationUpdateInProgress || _bulkAdding) && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        if (e.CloseReason == CloseReason.UserClosing)
        {
            if (_exitPromptOpen || (_exitRequested && _queueWorkerRunning))
            {
                e.Cancel = true;
                return;
            }

            if (!_exitRequested &&
                ExitConfirmation.GetMessage(_queueWorkerRunning, _downloadQueue.PendingCount, _queueSaved) is { } warning)
            {
                _exitPromptOpen = true;
                DialogResult choice;
                try
                {
                    choice = AppMessageBox.Show(this, warning, "Close Media M8?",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                }
                finally
                {
                    _exitPromptOpen = false;
                }

                if (choice != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                _exitRequested = true;
                if (_queueWorkerRunning)
                {
                    // Keep the message loop alive until the worker has drained
                    // its process and disposed it. Do not start another item.
                    e.Cancel = true;
                    SetUiBusy(true);
                    _mainMenu.Enabled = false;
                    _btnPaste.Enabled = false;
                    _queueWindow?.Close();
                    StopButton_Click(null, EventArgs.Empty);
                    _status.Text = "Stopping downloads before closing...";
                    return;
                }
            }
        }

        // Windows shutdown is not delayed by a user confirmation.
        _exitRequested = true;
        _itemCancellation?.Cancel();

        SaveDownloadPreferences();

        _updateTimer.Stop();
        _updateTimer.Dispose();
        _updateCancellation.Cancel();
        _updateCancellation.Dispose();

        ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
        _downloadQueue.Changed -= DownloadQueue_Changed;
        _historyWindow?.Close();

        if (_queueWindow is not null &&
            !_queueWindow.IsDisposed)
        {
            _queueWindow.Close();
        }

        _previewCancellation?.Cancel();
        _previewCancellation?.Dispose();
        _previewCancellation = null;

        var previewImage = _previewThumbnail.Image;
        _previewThumbnail.Image = null;
        previewImage?.Dispose();

        if (_downloadProcess is null)
        {
            return;
        }

        try
        {
            if (!_downloadProcess.HasExited)
            {
                _downloadProcess.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.Write(
                $"Could not stop yt-dlp while closing: {ex.Message}",
                "ERROR");
        }
    }
}
