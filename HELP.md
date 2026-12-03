# Media M8 Help

**Media M8** *(pronounced “Media Mate”)* is a simple Windows app for downloading media from supported websites.

## Install or run portable

**Before installing or updating to v0.5.0:** install [Microsoft .NET 10 Desktop Runtime (Windows x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) directly from Microsoft if it is not already present. Both distributions require this runtime. Media M8 does not install it for you. The setup checks the prerequisite; a portable launch without a compatible runtime displays Microsoft's missing-runtime message.

Choose the Setup EXE for a normal Windows installation with a Start menu shortcut. Windows may ask for administrator permission to install the application. You can uninstall Media M8 from Windows Settings → Apps. Your downloaded media and per-user application data are left in place.

Choose the Portable ZIP if you prefer not to install Media M8. The .NET prerequisite still applies. Extract it to a writable folder and open MediaM8.exe. Keep portable.flag beside the executable. To remove a portable copy, close Media M8 and remove that copy's folder when you no longer need its contents.

## First-run setup

When you open Media M8 for the first time, it checks whether the supporting components are available. If any are missing, choose **Set up** to get Media M8 ready before pasting a link. Once setup is complete, the prompt will not appear again unless components are missing.

You do not need to install or configure these yourself. Media M8 downloads the missing components from the configured official project releases. It resolves each release once and verifies the selected asset sizes, SHA-256 digests and matching named checksums before placing the required tools in its `tools` folder (see Application data below). If verification fails or the selected release assets become unavailable, retry the setup or update. There is no unverified fallback.

Successful tool installations save dated local verification receipts in `tools/provenance/`. These are records of the installed bytes at that time, not independent publisher authentication or a guarantee of current file integrity.

Before replacing a tool group, Media M8 stages and verifies the new files, preserves the prior files and receipt, and records the recovery information locally. FFmpeg and ffprobe are one group. If replacement fails, Media M8 attempts to restore the previous group. If interrupted or unable to finish recovery, it will not use the affected group until recovery succeeds. Retry setup or **Tools → Update download tools** after closing other processes using the tools and checking available disk space and folder permissions. Do not remove pending recovery records or backups. Other groups already successfully updated remain updated; this is not a transaction over all tools.

Tool updates need exclusive access to that copy's tools directory. Finish active downloads, previews or tool checks, including in other Media M8 copies using the same data directory, and retry if the tools are in use. Installed and portable copies with separate data directories remain independent. Successful replacement requires extra temporary disk space. Media M8 cleans its own known workspace files when possible; an interrupted or incomplete operation can retain recovery files for a later retry or inspection. Never treat a recovery record as proof of independent publisher authenticity.

The components are:

- **yt-dlp** — handles supported websites and media downloads;
- **FFmpeg / ffprobe** — handles media conversion and inspection;
- **Deno** — provides the JavaScript runtime used by supported extractors when needed.

Choosing **Cancel** leaves the missing components uninstalled. You can complete setup later by clicking **DOWNLOAD** with a valid link. If setup fails, you can try again the same way.

You can check or refresh these components later through **Tools → Check download tools** and **Tools → Update download tools**.

**Check download tools** is a manual health check, not an update or security audit. It compares current member sizes and SHA-256 digests with existing local acquisition receipts, under the shared tool-use lease. Details separates executable startup, version comparison and provenance. **Ready — digest matched** means the current bytes match the local receipt and the tool starts; it does not mean independently authenticated, free of vulnerabilities or compatible with every website. FFmpeg and ffprobe share one receipt and recovery group. Their automatic version comparison remains unavailable; yt-dlp and Deno compare parseable versions with official latest release information when available. An unavailable comparison is not evidence that a tool is up to date.

**Legacy — unverified** means a tool has no local receipt; successful startup does not establish a digest match. **Attention required** means a receipt/member cannot be validated or recorded bytes differ; the manual check does not start the affected group. **Recovery required** means an incomplete or inaccessible recovery state prevents the check. No receipt is created or repaired by checking, and no new automatic execution gate is introduced. Use manual **Update download tools** when repair or refresh is needed. Close other copies and preserve recovery evidence; do not delete recovery markers to bypass a check. Installed and portable tool directories remain independent. See [Security policy](SECURITY.md) and [maintenance review](RELEASE-ALIGNMENT.md#tool-maintenance-and-advisory-review) for supported versions and review triggers.

## Application data

The portable ZIP includes a file named `portable.flag`. Keep that file next to `MediaM8.exe`. The portable folder is the product storage root; durable settings, presets, history and queue live in `data/`, rebuildable update metadata in `cache/`, external tools in `tools/` and diagnostics in `logs/`.

Without the marker, Media M8 uses installed mode with the same logical layout under `%LOCALAPPDATA%\Media M8`. The download destination remains whatever you choose in **Save to**.

### Upgrading existing application data

Close all Media M8 copies, including older versions, and back up the entire applicable product storage root before upgrading. Keep the portable marker beside the executable. On normal startup, Media M8 moves the known root-level settings, presets, history and queue JSON files into `data/` without rewriting or overwriting them. It moves the old update cache into `cache/` when possible. Existing tools, logs, distribution files, media, download archives and unrelated files stay in place. Known inactive empty legacy coordination files may be removed; other legacy coordination and recovery files are retained. The `data/storage.lock` file coordinates new-version startup and migration; its presence alone does not mean the application is running.

If a durable file is invalid, locked, inaccessible, or present at both the old and new locations, startup stops with an explanation instead of choosing or resetting data. Close all copies, back up both locations and deliberately resolve conflicts before restarting. A partially completed migration can continue on restart; already moved files remain in `data/`. Cache conflicts or failures are logged and do not prevent access to healthy durable state; the old cache is retained where possible and the new cache is refreshed normally. Direct directory/file links in managed migration paths are refused; this is not a security sandbox or a guarantee against arbitrary concurrent path changes.

Installed and portable state remains independent. Older versions do not recognize the new paths. Do not run older and newer executables against the same storage root concurrently: older versions do not participate in the new migration lease, and detection of active legacy copies is not exhaustive. For downgrade or manual rollback, close all copies and back up both locations; restore the chosen compatible backup, or deliberately move the current known JSON files from `data/` to their old root locations without overwriting conflicting files. The cache may be refreshed. Older portable appearance settings under the installed root are not imported automatically. Do not copy coordination files as live state.

Existing data is not automatically moved or deleted.

### Local data and privacy

Treat application data, downloaded media and diagnostics as private. Media M8 uses ordinary local files, not an encrypted application vault. Windows account permissions, folder permissions and any backup or synchronization software you use determine who else may access them.

| Local data | Contents and retention |
| --- | --- |
| `data/settings.json` | Appearance, selected destination, format and quality preferences; retained until changed or removed. |
| `data/presets.json` | Named format/quality presets; retained until explicitly removed. |
| `data/queue.json` | Original URLs, titles, output paths, request options, order and paused/waiting/stopped state needed for explicit resume/retry; saved as the queue changes. |
| `data/history.json` | Original URLs, titles, destinations, request options, timestamps and recorded outcomes; retained until explicitly cleared. |
| History CSV | Explicitly exported copy of the selected history view; contains original links and paths. You choose where to save it and how to retain or share it. |
| `logs/MediaM8-*.log` | Session timestamps, technical context, tool output, errors, local paths and potentially titles/identifiers; retained unless you explicitly clean up eligible old logs or manage files yourself. |
| `tools/` | Executables, release/asset provenance receipts and temporary recovery state when necessary; no media history intended in receipts. |
| `cache/update-check.json` | Last successful application release check time, version and release URL, refreshed by subsequent successful checks. |
| `data/archives/v1-<destination-key>/` | Format-specific native archive records and coordination locks. Separate installed/portable product roots. |
| Selected download folder | Final media, retained output recovery workspaces and any untouched legacy archive files; independent of history and logs. |
| Temporary workspaces and lock files | Tool/application update, storage and export staging or coordination; cleanup is scoped to owned files. Failed or interrupted work can leave files for recovery. |

Installed and portable data locations stay separate. No automatic history or session-log expiry is implemented. **Tools → Clean up old logs...** previews eligible recognized logs older than 30 days and requires confirmation; **Clear history** is a separate explicit action. Neither removes downloaded media, exported CSVs or archive files. Keep any necessary recovery files and close the relevant app before manually managing data. Uninstalling does not remove per-user data or downloaded media.

### Network and external processing

- Entering or pasting a supported HTTP(S) link can start a metadata preview before you click DOWNLOAD. The local yt-dlp process receives that URL and may contact the source or related services; Media M8 also fetches the returned HTTP(S) thumbnail. Clipboard detection alone does not submit a request.
- Explicit downloads and playlist preparation pass the original links and relevant local output/tool arguments to yt-dlp and use FFmpeg/ffprobe and Deno as applicable. These are separate processes, not a security sandbox. Their behavior can depend on their versions, configuration, source/provider services, proxies and the local environment.
- Media M8 checks its GitHub release information automatically when a successful check is due (seven-day interval) and when requested. Tool health checks can request upstream version information. Explicit setup, tool refresh and application update retrieve release metadata/assets from their configured GitHub sources and asset hosts. These requests include ordinary network metadata such as IP address and applicable client headers; provider policies apply. User media URLs are not needed for the app's GitHub release-check requests.
- Opening Help or release links launches your browser. The reviewed application-owned code has no identified account service, analytics endpoint or automatic diagnostic-log upload. This is a source review, not a capture of all network traffic or a guarantee about third-party tools, operating-system services or externally configured software.
- Windows-managed crash reporting is separate; see [Windows diagnostic reporting](#windows-diagnostic-reporting). Media M8 does not change Windows settings.

## Quick start

1. Copy the link to the video, audio or playlist you want.
2. Paste it into **Link to download**.

   When you activate Media M8 with an empty link field and a single plausible HTTP or HTTPS link on the clipboard, a small hint appears above the field. Click the existing **Paste** button to use the clipboard content explicitly. Detection never changes the input, starts a preview or download, or adds a queue item by itself. It does not run in the background or store clipboard text. The hint only checks URL syntax, not whether the source is supported.
3. Wait for the **Preview** to appear so you can check that Media M8 found the right media.
4. Choose **MP3** or **Video**.
5. Choose the quality you want.
6. Check the **Save to** folder.
7. Click **DOWNLOAD**.

Media M8 shows progress at the bottom of the window. After a successful download, **Download completed.** remains visible and **Open folder** opens the folder used for that download.

When several downloads run in the queue, the final status shows the results. **Open folder** opens the folder of the last completed download. **Open folder when finished** still opens the folder automatically if selected.

## Remembered choices

Media M8 remembers your download folder, MP3 or Video selection and both quality choices when you close the application normally. If a saved folder is no longer available, Media M8 uses its default Downloads folder. Unrecognized saved quality choices use the normal defaults.

The playlist option remains off at every launch. The link field is not saved; waiting and stopped queue requests are saved locally. Portable and installed copies keep their own settings, including appearance.

## Display and keyboard

Media M8 uses the Windows system DPI and text-size setting at launch. Restart Media M8 after changing display scaling or accessibility text size. If a window is larger than the available screen, scroll to reach its controls.

Use Tab and Shift+Tab to move between controls, arrow keys to choose the download type or quality, Space to toggle checkboxes or activate a focused button, and Alt to access the menus.

## Playlists

**Download playlist** is off by default.

Turn it on when you intentionally want the full playlist, such as an album or a playlist with multiple items.

Media M8 prepares the playlist first so it knows how many items there are. It then downloads the items one at a time.

Leave **Download playlist** off when you only want the single video or audio item from the pasted link.

## Queue several downloads

Start the first download normally with **DOWNLOAD**.

While it is running, paste another link and choose its settings. The button changes to **ADD TO QUEUE**. Each queued item keeps the settings that were selected when it was added.

If an equivalent request is already waiting or downloading, Media M8 asks before adding another copy (including when you use Retry). Choose **No** to leave the queue unchanged, or **Yes** to add it anyway. The comparison uses the pasted URL, destination, selected format and relevant quality, playlist and archive options. Different titles, the inactive quality selection and the open-folder option do not distinguish otherwise equivalent downloads. URL aliases are not resolved; this check is independent of the download archive.

Media M8 downloads exactly one queue item at a time and automatically starts the next waiting item when the current one finishes.

Choose **Queue → Add multiple links...** to add several links at once. The dialog shows the current format, quality, Save to folder, playlist, archive and open-folder options; these apply to every link. Paste or type one HTTP or HTTPS link per line. Empty lines are ignored, and invalid line numbers must be corrected before anything is added. A second unescaped web address in the path is treated as an invalid line; separate the links with a newline. Media M8 does not automatically split ambiguous addresses. Click **Add to queue** explicitly; Cancel adds nothing. Duplicate requests use the same confirmation as single links, including duplicates within the batch. The summary reports accepted links and declined duplicates. Existing single-link input is kept. An idle unpaused queue starts normally, a paused queue stays paused, and an active download can finish while duplicate confirmations are open; the next item waits until the batch review is complete. There is still only one worker.

Open **Queue → Open Queue** to see the queue. The queue window shows each item as Pending, Downloading, Completed, With skips, Skipped, Failed or Stopped.

From the queue window you can:

- retry a selected Failed or Stopped item with **Retry**; a new Pending item is added at the end using the original settings, while the original attempt stays in the queue results;
- move a selected Pending item earlier or later using **Move up** or **Move down**;
- remove a selected Pending item;
- clear Completed, Failed and Stopped items;
- choose **Pause Queue** to let the current download finish but prevent the next Pending item from starting;
- choose **Resume Queue** to continue with the next Pending item.

Pause Queue does not pause the download that is already running. Retrying and reordering while paused do not resume the queue. The active download cannot be moved.

Media M8 saves waiting and stopped requests, including their original settings and order, in `queue.json` in the active application data location. On restart, waiting downloads are paused until you choose **Resume Queue**. An interrupted active request is restored as Stopped and can be retried explicitly; no active download is automatically resumed. Completed, skipped and failed rows are not restored into the queue; recorded outcomes are available separately in Download History. The paused state is remembered.

If you close Media M8 while a download is active or items are waiting (including a paused queue), Media M8 asks for confirmation. Choose **No** to keep the application and queue running normally. Choose **Yes** to stop the active download, if any, keep waiting requests and close Media M8. Already downloaded files are kept.

If the saved queue is unreadable or another instance is using the same application data location, Media M8 warns you and leaves the existing saved queue untouched. Changes in that session cannot be saved. Close the other instance or back up the unreadable `queue.json` while Media M8 is closed before trying again. If saving fails during a session, the previous saved state may reappear when you reopen the application; review it before resuming.

## Download History

Open **Queue → Download History** to see recorded download outcomes, newest first. Select an entry to see its date, title, link, original download settings, destination and result details. Completed, With skips, Skipped, Failed and Stopped outcomes are recorded when the worker reports the result; each retry is a separate attempt. Pending requests and abrupt process termination without a reported result do not create history entries.

Use **Search** to find recorded titles or URLs (case-insensitive substring matching), and **Outcome** to narrow results to a single recorded outcome. Both filters apply together; the status shows matching and total counts. **Reset** clears both filters. Empty history and no matches are shown separately. Filtering does not change the stored records or fetch new titles.

**Open folder** opens the selected record's destination only if it is available; history does not verify that a media file still exists. **Clear history** requires confirmation and clears all history records, including records hidden by filters, not downloaded files, the queue or download archives. **Refresh** reloads the local records while keeping the filters.

**Export view...** saves the current visible records in their displayed order (all records when no filters are active). The Save dialog shows the captured record count; later refreshes do not change that snapshot. Choose a `.csv` destination and explicitly confirm replacement of an existing file. Empty views cannot be exported. The export is local and does not change history, the queue or downloaded files. CSV uses comma separators, CRLF line endings, quoted fields with doubled internal quotes, UTF-8 with BOM, and these stable headings: `RecordedAtUtc,Outcome,Title,SourceUrl,Format,Quality,Destination,Verification`. Dates use ISO 8601 UTC. Potential spreadsheet formula prefixes (including after leading whitespace/control characters) are neutralized with a leading apostrophe; keep those protections when importing or re-saving in spreadsheet software. Some regional spreadsheet configurations require selecting comma as the delimiter. Recorded outcomes do not verify file existence. Exports contain private URLs and paths; share only when intended.

History is stored locally in `history.json` in the active application data location. It includes the original links and paths, so treat the file as private. Installed and portable copies have separate history. Unreadable history is preserved; if needed, close Media M8, move the file to a backup location and restart. A history storage failure does not change the download outcome, but the failed history write may be missing from the record. Older logs are not imported.

## Stop a download

Click **STOP** while a download is active, while Media M8 is preparing a playlist, or while it is waiting for a network recovery attempt.

STOP ends the current queue item, including the rest of that item's playlist. If other queue items are waiting, Media M8 continues with the next one.


## Skip files you already downloaded

When **Skip items I've downloaded before** is checked, Media M8 skips items recorded in the download archive. Archive-only results are marked **Skipped — already downloaded** instead of Completed, and do not open the output folder. Playlists with both completed and archive-skipped items show **With skips** and their result counts. Queue summaries count queued requests, not individual playlist files. Media M8 keeps independent native archives for MP3 and video in its own application data, under `data/archives/v1-<destination-key>/downloaded-mp3.txt` and `downloaded-video.txt`. A source recorded for video does not block MP3 and vice versa; quality changes do not create a separate archive. The destination key is the versioned lowercase SHA-256 of the UTF-8 normalized fully qualified destination path (trailing separators normalized, invariant uppercase on Windows). This is a logical path identity, not a physical folder identity: moved or renamed destinations, aliases, redirected paths, and distinct product roots may have separate records; case-sensitive Windows directories are not distinguished by case alone. Archive files do not travel with moved media. An archive entry does not prove the file still exists; deleting a media file does not clear its record.

Existing destination-local `downloaded.txt` files and their old lock files are left untouched, even if unreadable. They do not reliably distinguish formats and are not imported, renamed, scanned or deleted. A legacy-only item can be offered again on an explicit download; if its final filename already exists, Media M8 reports a conflict and preserves both the existing file and newly processed media. Older versions continue to use their old destination-local archive and do not recognize the internal records. Back up the application's `data/` directory, including archives, before upgrade or downgrade; close all copies before manual changes. No automatic re-download or archive migration occurs.

Archive records are committed only after the final media is delivered. Each internal archive has a stable `.mediam8.lock` companion for cooperating copies using the same product root, destination and format. The lock's presence alone does not indicate an active download. Separate roots do not share archives. External file replacement and path races are not fully coordinated. If archive access fails, the download fails visibly rather than silently disabling skipping. Unchecking the skip option does not read or write archive storage.

## Safe output processing

Each media item is downloaded and converted inside a unique `.MediaM8-output-<ID>/` workspace in the selected destination, rather than processing existing files in that folder. Managed downloads and playlist preparation ignore external yt-dlp configuration files and plugin directories. This is not a security sandbox. The supported tool reports the final path and Media M8 uses ffprobe to check the requested media type before moving the file to its normal filename without overwriting existing files. This is a format/stream check, not a full decode or source-identity guarantee.

If the final filename already exists, Media M8 reports a conflict rather than overwriting it, reusing it as input, renaming automatically or claiming it is the requested source. The existing file and newly processed media remain available separately. MP3 extraction normally leaves only the final MP3 in the selected destination; temporary source video is processed inside the workspace. A same-name conflict can occur even for identical media when archive skipping is disabled.

A stopped, interrupted or failed item may retain partial or final files and archive evidence in its workspace; see Details or the session log for the location. The automatic bounded network retry uses the same workspace if no final output or archive record was already produced; an explicit later Retry starts a new workspace. Successfully delivered or skipped items are cleaned when safely possible; unexpected files are retained rather than recursively removed. Close all relevant copies before inspecting, manually recovering or removing retained workspaces. Do not copy staged archive data over the live archive without reviewing it. No automatic expiry is applied. Retained workspaces consume disk space.

If archive persistence fails after publication, Media M8 reports **Media delivered; archive not saved**. The media remains delivered and the recovery evidence is retained. Do not retry blindly. An interrupted application can leave a delivered file without an archive entry; media publication and archive persistence are separate commits, not a single atomic transaction.

## Preview

For supported links, Media M8 can show:

- title;
- uploader or channel, when available;
- duration for a single item;
- playlist item count;
- thumbnail, when available.

Some websites provide less information than others, so not every field will always be shown.

## Updating Media M8

**Upgrading from v0.4.0 or earlier:** install Microsoft .NET 10 Desktop Runtime (x64) before starting the update. The older portable updater cannot check this new prerequisite before replacing the executable. If the updated app cannot start because .NET is missing, install the runtime directly from Microsoft and reopen MediaM8.exe; keep the existing portable marker and data.

When **Update available** appears, click it or use **Help → Check for Updates**. Choose **Download update** to fetch the matching package for your current distribution. Media M8 verifies the package against the SHA-256 digest published by GitHub before offering to continue.

After the download, confirm the update or choose Cancel. Finish the active download and pause any waiting queue before updating. Queue changes must be saved before updating.

- **Installed:** Media M8 closes and opens the Windows installer. Complete the installation using its normal prompts.
- **Portable:** Media M8 closes, replaces its executable and restarts. Existing tools, logs, settings, saved queue and the portable marker are preserved; normal startup applies any required application data migration. If replacement fails, the updater reports the problem and attempts to restore the original executable.

Both update modes wait for Media M8 to close before applying the verified package. Cancelling the installer lets you reopen the existing application. The update helper removes its temporary files when safe; a helper executable that is still in use is cleaned on a later start. Abandoned marked update workspaces are cleaned after one day. Recovery backups and unrelated files are preserved.

If a matching package or its published digest is unavailable, the guided update cannot continue. You can still choose **Open release page**. Nothing is installed without your confirmation.

## If a download fails

The download tool has its own bounded retries. If an individual media download still fails with an explicitly recognized temporary network error, Media M8 waits five seconds and makes at most one additional attempt of that same item. The status and Details show the recovery; STOP cancels it, including during the wait. Earlier playlist items are not restarted. Partial files in the current owned workspace may be reused during the automatic recovery attempt where the source supports continuation; an explicit later Retry does not adopt an earlier workspace. Resuming from the exact previous byte is not guaranteed. Unavailable fragments now cause a failure instead of being silently skipped. Permanent, unknown, mixed and post-processing failures do not trigger this automatic recovery. If recovery fails, the normal error dialog and Failed outcome remain.

Media M8 shows a plain-language error and a suggested next step where the reported failure provides sufficient evidence. Website access refusal, missing media, rate limits, server problems, secure connection failures, unavailable formats, missing processing tools and conversion failures have separate guidance. A website refusing access is different from a local folder permission problem. Unknown or conflicting diagnoses retain a generic message; the technical error is still available under Details. For a known download-tool problem, use **Tools → Check download tools** or **Update download tools** as suggested. Some website or extractor problems require a fix in the download tool; updating does not guarantee that the link will work immediately. No tool update, setting change or retry is initiated by the error dialog.

Media M8 checks that the Save to folder can be written to before adding a request and checks it again when a queued request starts. If the selected drive is disconnected or the folder becomes unavailable, reconnect it or select another folder. If a queued request fails, reconnect or restore its original folder and use Retry, or add the link again using a different Save to folder. For a full disk, free space or choose another drive. Media M8 does not estimate required space when the final media size is unknown.

Choose **Details...** in the error window if you need the technical information. You can also open the session logs through **Tools → Open logs**.

**Before sharing diagnostics:** new session logs, the main Details view and technical error details omit recognized contiguous HTTP(S) web addresses, including their path and query text. This is a limited display/logging safeguard, not complete anonymization. Local paths, filenames, titles, media identifiers, other credentials or tokens, encoded or split addresses, screenshots and old logs may still contain private information. Original requests, history and CSV exports intentionally retain their links and paths. Review a separate copy of the smallest relevant excerpt, replace private values with synthetic placeholders and retain only the necessary error code, tool/version and context. Do not post raw logs, history files, exported CSVs, credentials or private links in a public issue. For security concerns use the private channel described in [SECURITY.md](SECURITY.md). Nothing is uploaded or rewritten by this diagnostic safeguard.

## Supported websites

Media M8 uses yt-dlp for website support. yt-dlp supports many websites, and that list changes over time.

Current yt-dlp supported-sites list:

https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md

A listed site can temporarily stop working when that website changes. Some sites not listed explicitly may still work through generic or embedded-media support.

## Useful menu options

**File**
- **Open download folder** — opens the current Save to folder.
- **Exit** — closes Media M8.

**Tools**
- **Check download tools** — checks whether Media M8's local download tools are present and working, and reports updates where they can be compared reliably.
- **Update download tools** — downloads fresh verified copies from the official project releases. Nothing updates automatically in the background.
- **Appearance → Match System / Light / Dark** — follows the Windows app theme by default, or lets you force Light or Dark. Your choice is remembered for the next launch.
- **Open logs** — opens the folder containing Media M8 session logs.
- **Clean up old logs...** — explicitly previews recognized `MediaM8-yyyyMMdd-HHmmss.log` files in the active logs folder whose last modification is more than 30 days old. Confirm permanent removal of the displayed candidate count (default No). Only those candidates are rechecked and may be deleted. Current, active/locked, changed, linked or unrelated files and directories are preserved; directory links are refused, not traversed. The result reports removed, skipped and failed candidates separately from entries not selected and inspection failures. Installed and portable logs stay separate. No automatic retention or deletion of other application data.

**Presets**

Choose **Presets → Built-in presets** for these options, in menu order:
- **MP3 — Best quality**
- **MP3 — 320 kbps**
- **Video — Best quality**
- **Video — 1080p**

Built-in and custom presets have separate submenus, followed by the save and remove actions.

Choosing a preset only updates the existing download type and quality controls. You can still change those controls manually afterwards. Applying a preset never starts a download.

Choose your MP3 or Video format and quality, then select **Presets → Save current as preset...** and enter a name. Apply a saved preset from **Presets → Custom presets**. To remove one, choose **Presets → Remove custom preset** and confirm. Names must be unique among custom presets (ignoring case); existing entries are not silently overwritten. Built-in presets remain unchanged.

Custom presets store only the format and its selected quality, not the link, destination or other download options. They are saved in `presets.json` in the active application data location, separately for installed and portable copies. Invalid or unreadable preset data is not applied or overwritten; built-in presets still work. If necessary, close Media M8 and move the unreadable file to a backup location before reopening.

**Help**
- **Media M8 Help** — opens this page.
- **Check for Updates** — checks GitHub Releases for a newer stable version. Media M8 checks quietly shortly after startup if no successful check has been recorded in the past seven days. The last successful check and its result are remembered separately for installed and portable copies, including across restarts. Manual checks remain available at any time. If a newer stable release is available, **Update available** appears in the menu bar; click it for release information. Media M8 never installs an update automatically.
- **About Media M8** — shows version and project information. Choose **Bundled .NET host licences** to read the apphost MIT licence and notices offline. The `dotnet-licenses` directory in new packages carries readable copies. After an executable-only portable upgrade, the About viewer reflects the running executable. The separately installed Microsoft runtime is supplied by Microsoft under its applicable terms.

### Windows diagnostic reporting

The separately installed Windows .NET runtime may include runtime diagnostic information in Windows Error Reporting crash reports. Depending on Windows settings and policy, these reports may be sent to Microsoft. See [Microsoft's privacy statement](https://go.microsoft.com/fwlink/?LinkID=824704) and [Windows Error Reporting guidance](https://learn.microsoft.com/en-us/troubleshoot/windows-client/system-management-components/windows-error-reporting-diagnostics-enablement-guidance). Media M8 does not change Windows diagnostic settings. Do not treat this notice as a complete audit of network activity or crash-report contents.

## Dialog appearance

Application-owned warnings, errors, information and confirmations follow the selected Light, Dark or Match System appearance. Confirmation buttons retain their original default choices. Windows file/folder dialogs, external installers, standalone updater-helper errors and the emergency unhandled-error dialog remain native Windows UI.

## Project

Media M8 is open source:

https://github.com/Zeekroket/Media-M8
