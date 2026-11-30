# Release and dependency alignment — #118

Baseline: d3fe12ecf89f83b958ac9116381f036719d6bcb3, 2026-11-30. Documentation review only; not a security audit or release approval. Roadmap 5 (#110), target v0.5.0 and issue order unchanged.

## Dependency inventory — declared baseline

| Component | Acquisition and declared identity | License evidence and remaining verification |
|---|---|---|
| yt-dlp | Runtime download: yt-dlp/yt-dlp latest release, yt-dlp.exe, SHA2-256SUMS | Upstream source Unlicense; PyInstaller bundled executable GPLv3+ according to upstream. Exact resolved release, actual binary digest, notices/source obligations and distribution role pending. |
| FFmpeg and ffprobe | Runtime download: yt-dlp/FFmpeg-Builds latest tag, ffmpeg-master-latest-win64-gpl.zip, checksums.sha256; two binaries extracted | Explicit GPL archive; exact build/version, component licenses, notices/source obligations, archive and binary identities pending. |
| Deno | Runtime download: denoland/deno latest release, deno-x86_64-pc-windows-msvc.zip and .sha256sum | Upstream MIT; exact resolved release, bundled notices and artifact identities pending. |
| .NET runtime | Project declares net10.0-windows, win-x64, SelfContained, PublishSingleFile, native libraries for self-extract | Exact runtime pack/patch version, native contents, notices and published digest pending build/restore evidence. |
| Inno Setup | Build/packaging tool, documented 6.3+ | Actual installed version and applicable license/redistribution review pending. |

Sources: [RuntimeToolManager](https://github.com/Zeekroket/Media-M8/blob/d3fe12ecf89f83b958ac9116381f036719d6bcb3/src/MediaM8/RuntimeToolManager.cs), [project](https://github.com/Zeekroket/Media-M8/blob/d3fe12ecf89f83b958ac9116381f036719d6bcb3/src/MediaM8/MediaM8.csproj), [README](README.md), [yt-dlp licensing](https://github.com/yt-dlp/yt-dlp#licensing), [FFmpeg legal](https://ffmpeg.org/legal.html), [Deno license](https://github.com/denoland/deno/blob/main/LICENSE.md). Upstream declarations are not final artifact-specific clearance.

The runtime manager verifies downloaded assets against upstream SHA-256 values before placement. Record archive and extracted binary identity separately. Actual machine versions/hashes, full resolved dependency graph and signature/attestation evidence are not established by this source review. No live tools downloaded or executed here. A hash comparison alone does not establish independent authenticity. Preserve explicit setup/update actions and verify provenance, controlled replacement and recovery before changing the implementation.

### Evidence to capture on the authorized Windows machine

For every installed/packaged component: name, purpose, direct/transitive/build/runtime role, acquisition route, resolved release/tag, actual version, expected digest/source, measured SHA-256, signature or attestation verification status, artifact-specific license/notices/source availability, distribution role, advisory review date, patch/recovery plan, evidence and decision. Use Unknown if not established; never substitute a current upstream release for the installed version.

Record .NET SDK and actual resolved runtime pack versions from the build/restore/publish evidence (not only the target framework). Keep build/test dependencies separate from shipped components. Record the installer and portable SHA-256 and actual installed executable signature/version. Preserve machine-specific paths, URLs, credentials and logs privately.

## Quality gate mapping

The status column describes evidence availability, not pass/fail for the next release. All new release validation remains not run in this review.

| Gate | Existing evidence / scope | Remaining work |
|---|---|---|
| QG-01 Functional | README and release checklist; deterministic regression procedure | Normal authorized MP3/video and playlist/queue cases; verify actual expected output format, presence and usability; distinguish archive skip, failed and stopped. |
| QG-02 Integrity | Existing package preflight and data-preservation requirements | Verify source and existing user data unchanged during normal, interrupted and cancelled work; package and actual installed artifact checks. |
| QG-03 Dependencies | Declared inventory above | Resolve actual versions, hashes, direct/transitive/native/build roles and notices; assess obligations before release. |
| QG-04 Security | SECURITY.md, explicit setup/update, hash checks, local data | Review publisher provenance/signature support, advisories, patch policy, privacy/data flow and recovery privately; don't infer security from signing. |
| QG-05 Accessibility | DPI and keyboard support documented | Test keyboard navigation/focus, Narrator labels/status, scaling/text size, contrast and theme/error dialogs; record findings. |
| QG-06 Recovery | #91, #111, #112 | #91 explicitly deferred; controlled authorized update/failure tests, bounded cancellable recovery and actionable guidance; do not duplicate issues. |
| QG-07 Distribution | Installer and portable, existing signed preflight | Actual installed/portable and prior-version upgrade evidence; #92 notification from v0.4.0 or later. |
| QG-08 Documentation | README, HELP, CHANGELOG, RELEASE, SECURITY | Reconcile version, actual shipped scope, licenses/limitations and supported versions at release; not a retroactive compliance claim. |
| QG-09 Acceptance | Explicit maintainer approval and exact-head CI/local/manual records | Record each gate with evidence and date, applicable exception, residual risk and approval; no automatic release. |

Privacy: #112 already includes safe diagnostics; #115 already requires explicit local export and formula-injection safety; #116 already requires scoped, confirmed cleanup. #113/114/117 preserve existing user experience. Do not duplicate those work packages.

## Roadmap 5 execution preparation — #111

Existing code reviewed: DownloadPlanner, DownloadFailure, PlaylistProcessRunner and MainForm at baseline. DownloadPlanner prepares the playlist; MainForm runs one item at a time and currently propagates a nonzero process outcome. FriendlyDownloadFailure already recognizes connection and several permanent error classes; user-facing classification is not automatically suitable as retry eligibility. Preserve STOP/exit, archive handling, queue order and existing partial-file behavior. Before implementing, inspect effective yt-dlp retries/defaults for the exact installed version; no duplicate or unbounded retry layer. Proposed acceptance design: retry only supported explicit transient evidence, never access/unsupported/storage/cancel/unknown outcomes; bounded attempts and cancellable wait, preserve same item and request; no success until actual successful result. Test single and playlist ordering, exhaustion, permanent failure, cancellation during wait and normal download; verify controlled network interruption locally. No numeric retry policy or code approved by this document.

## Follow-up sequence

Continue #111 then #112 and remaining approved #110 issues in their existing order while #91 awaits authorized testing. In parallel prepare actual dependency/release evidence and privacy/accessibility checks under #118. Review whether separate implementation issues are required after evidence (provenance, patch/rollback, output checks or accessibility); do not change runtime code or create duplicate issues here. Resolve applicable gates or obtain explicitly scoped exceptions before release approval. The #91 deferral is not a pass and does not automatically apply to later release decisions. No new license, version, package, telemetry or release authorized.
