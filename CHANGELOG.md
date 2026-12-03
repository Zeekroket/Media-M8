# Changelog

All notable changes to Media M8 will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project follows [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.6.0]

### Changed

- Clarify the About link and licence viewer as .NET apphost licences; the desktop runtime remains separately installed.

- Extend the existing manual tool health check with current local receipt digest comparison, separate legacy/unavailable/recovery states and maintenance guidance; no automatic update or independent authentication claim.
- Organize durable application state under `data/` and update metadata under `cache/`, with non-overwriting legacy migration, recovery guidance and unchanged tools, logs and download destinations.
- Resolve download tools and their checksums from one upstream release snapshot, verify exact asset sizes and SHA-256 digests before installation, and save local tool provenance receipts.
- Preserve previous download-tool groups and verification receipts during replacement, recover interrupted or failed activation, and prevent incomplete groups from use. Coordinate updates with active previews, checks and downloads.
- Omit recognized web addresses in new diagnostic logs and Details, warn before sharing remaining private information, and document local data, retention and network boundaries without changing original download records or CSV exports.

### Fixed

- Separate native MP3 and video download archives by normalized destination in application-owned data; preserve legacy archives and commit records only after safe delivery.
- Isolate per-item download and postprocessing from existing user media; verify final output, publish without overwriting, retain recovery artifacts on failure and commit native download archives only after delivery.
- Improve visibility of the existing Media M8 icon on dark taskbars and title bars with a light outline, retaining its original artwork and all icon sizes.

## [0.5.0]

### Added

- Explicit, confirmed cleanup of recognized session logs older than 30 days, preserving current, active, linked and unrelated files.
- Explicit UTF-8 CSV export of the current download history view with spreadsheet formula-prefix protection and overwrite confirmation.
- Search recorded download history by title or URL and filter by recorded outcome without changing stored records.
- Add multiple newline-separated links through the Queue menu, using a single settings snapshot, validation and existing duplicate confirmation.
- More specific failure diagnosis and actionable guidance based on terminal error evidence, with a generic fallback for conflicting or unknown causes.

- One cancellable recovery attempt for a recognized transient network failure, with bounded native retries and failure instead of silently skipped unavailable fragments.

### Changed

- Media M8 now requires Microsoft .NET 10 Desktop Runtime (Windows x64), installed separately from Microsoft. Install it before upgrading from v0.4.0 or earlier. The application remains a single executable with installed and portable packages; the installer checks the prerequisite. The runtime is no longer bundled.

- Group the four existing built-in presets in a dedicated submenu, order Best before the fixed-quality choice for each format, and separate custom preset management actions.

- Document release quality gate mapping and dependency evidence requirements; no application behavior change.

### Fixed

- Abort developer builds before publishing when the exact target MediaM8.exe is running; report the path and PID(s), without stopping processes or changing user data.
- Use the existing Media M8 application icon consistently for application-owned windows without changing native dialogs or deliberately hidden icons.

## [0.4.0]

### Added

- Non-intrusive clipboard link hint on main-window activation; explicit Paste remains required.
- Named custom download presets for supported MP3 and video format/quality combinations, saved locally.
- Local download history with recorded outcomes, original request details, destination access and explicit clearing.
- Warn before adding or retrying an equivalent pending or active download request, including restored queue items.
- Persist waiting and stopped download requests locally across restarts and updates; restore waiting work paused and interrupted work as Stopped.

### Fixed

- Follow the selected Appearance for application-owned warnings, errors, information and confirmation dialogs.
- Handle nullable queue owner-draw references without compiler warnings.
- Show the portable update completion dialog once, owned by the restarted main window after it becomes visible.

## [0.3.0]

### Added

- Release preflight for version alignment, package contents, requested signatures and SHA-256 digests, with a repeatable manual release checklist.
- Deterministic regression tests for download progress, queue operations, settings and release asset selection, required before release packaging.

### Fixed

- Wait for application exit before starting either update mode, verify the installer again at handoff and safely clean marked temporary update workspaces while preserving recovery backups.
- Validate destination folders before queuing and at execution, and explain storage and permission errors without guessing required disk space.
- Confirm application exit with active or pending downloads and finish process cleanup before closing.
- Allow STOP during playlist preparation, terminate the preparation process on cancellation, and continue with the next queued request.
- Explain the known VK extractor failure and recommend updating the download tools without changing extractor behavior.
- Allow independent activation of the main and queue windows while keeping a single queue window per session.
- Distinguish archive-only skips and mixed download results from fully completed downloads in the queue and final status.

## [0.2.0] - 2026-11-26

### Added

- Remember download folder, MP3/Video selection and quality preferences across sessions using the existing settings file; retain safe playlist defaults.

- System-DPI-aware layouts, Windows text-size support, improved tab order and keyboard focus in the queue.

- Guided application updates with mode-specific verified packages, explicit confirmation, and portable executable replacement without replacing local data.

- Quiet automatic checks for stable application updates, with a menu-bar notification when a newer version is available.

- Windows installer with Start menu integration and uninstall support, alongside the separately named portable ZIP.

- Retry failed or stopped queue items with their original settings and reorder pending downloads using Move up and Move down.

- Show a clear completed download or queue result and offer Open folder for the last completed download.

### Fixed

- Prevent the expanded download-tool details area from overlapping its buttons.
- Stop and reset the progress indicator when a download fails.

### Changed

- Separate installed and portable application data. Development builds and portable ZIPs include an explicit portable marker; installed mode uses per-user local application data.
- Offer a single first-run setup action at startup before the normal download workflow, retaining verified downloads and a retry option.
- Simplified technical wording in the main window so normal downloads no longer expose MKV, MP3-format labels, URL terminology or the downloaded.txt filename.
- Kept Download playlist as an explicit option, but changed its default to off to avoid accidental full-playlist downloads.
- Hid the technical log behind an optional Details control so the normal window stays focused on status and progress.
- Reordered the quality controls to Audio quality → Video quality and made both quality lists run from Best to lower quality.

## [0.1.0] - 2026-11-22

### Added

- Added a Paste button next to the download link field for one-click clipboard input.
- C#/.NET 10 Windows Forms application replacing the PowerShell proof-of-concept runtime.
- Self-contained single-file win-x64 publishing so end users do not need PowerShell or a separate .NET runtime.
- Direct process execution for yt-dlp from the application.
- Native asynchronous runtime tool installation for yt-dlp, FFmpeg, ffprobe and Deno with SHA-256 verification.
- Persistent per-session diagnostic logging under `logs/`.
- Dedicated Windows AppUserModelID so the Media M8 window has its own taskbar identity.
- Machine-readable yt-dlp progress tracking for download percentage, byte counts, speed, ETA and processing phase.
- Visible download progress with plain-language phase, percentage, speed and estimated time remaining.
- Playlists are prepared before downloading and then processed one item at a time so Media M8 knows the current item and total count.
- STOP button for safely ending the active download process and returning Media M8 to an idle state.
- Friendly download failure messages with a clear next action and expandable technical details.
- Automatic text preview for pasted media links, showing title plus uploader/channel and duration or playlist item count when available.
- Thumbnail image in the single-media preview when the source provides a usable image.
- Main menu bar with File, Tools, Presets, Queue and Help headings, plus working shortcuts to the download folder, logs and Exit.
- Dedicated user Help page, F1 shortcut and About Media M8 dialog with version, project link and third-party acknowledgements.
- Manual Check for Updates action using the latest stable GitHub Release, with no automatic installation.
- Download tool health check and manual verified refresh action for yt-dlp, FFmpeg/ffprobe and Deno.
- Simple built-in presets for MP3 Best, MP3 320 kbps, Video 1080p and Video Best.
- Session-only single-worker download queue with per-item setting snapshots and automatic next-item processing.
- Queue window with live item states, remove-pending, clear-finished and Pause/Resume Queue controls.
- Reassuring first-run setup wording with a Learn more link to dependency and verification information.
- Expanded About Media M8 screen with app icon, project links, author/copyright, MIT licence and third-party acknowledgements.
- Persistent Match System/Light/Dark appearance setting covering the main window, menus, queue, progress/status area and Media M8-owned dialogs.

### Changed

- Runtime dependencies are resolved from Media M8's local `tools` directory only.
- The original PowerShell implementation is no longer part of the application runtime.

[Unreleased]: https://github.com/Zeekroket/Media-M8/compare/v0.5.0...HEAD
[0.5.0]: https://github.com/Zeekroket/Media-M8/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/Zeekroket/Media-M8/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/Zeekroket/Media-M8/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/Zeekroket/Media-M8/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Zeekroket/Media-M8/releases/tag/v0.1.0
