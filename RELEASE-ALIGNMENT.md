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


## v0.5.0 Windows runtime distribution correction — #118

Technical direction accepted by the maintainer on 2026-12-01: retain the self-contained single-file application, both installed and portable distributions and the application MIT license. This is approval of the technical direction, not legal acceptance on behalf of the maintainer, distributors or users.

### Distribution inputs and provenance

The supplied Release/win-x64 dependency metadata lists Microsoft.NETCore.App.Runtime.win-x64 and Microsoft.WindowsDesktop.App.Runtime.win-x64 10.0.15; the ASP.NET Core pack observed during restore is not listed as a selected runtime pack. The previously reported package hashes and signature evidence apply to candidate commit `3de98edc86ef678225a53d180097e9820cb0a78b` only. See #118 and PR #132 for the detailed record.

The Release win-x64 self-contained single-file publish now records its resolved single-file host and bundle inputs in `$(IntermediateOutputPath)MediaM8.bundle-inputs.txt` at the SDK's PrepareForBundle target. This local build-input inventory is not a proof of the final byte-level bundle contents; correlate it with the same successful publish, dependency metadata, selected host/runtime package versions and signed output hash. The inventory includes local paths, stays in ignored obj output and must not be published or committed. Record only sanitized component names, versions, sources, relative artifact identities and digests. Missing host or bundle inputs are a build error for this release configuration.

### Applicable terms and technical acceptance criteria

- Preserve the Media M8 MIT license independently of the bundled Microsoft components. Review [Windows runtime licensing](https://github.com/dotnet/core/blob/main/license-information-windows.md), [Microsoft .NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) (especially section 3), and [asset licensing guidance](https://github.com/dotnet/runtime/blob/main/docs/project/licensing-assets.md). Check Windows SDK terms for any actually shipped affected binaries. A NuGet MIT label is not sufficient to establish applicable terms.
- Resolve the actual host, runtime pack and native/managed bundle inventory and associate each with exact source/artifact identities and the corresponding unmodified license and notice texts. The local NETCore pack includes third-party notices. WindowsDesktop root-level search did not return notices; [WinForms](https://github.com/dotnet/winforms/blob/v10.0.15/THIRD-PARTY-NOTICES.TXT) and [WPF](https://github.com/dotnet/wpf/blob/v10.0.15/THIRD-PARTY-NOTICES.TXT) tag-specific upstream notice files were located, but their applicability to the exact shipped assets must be established. Do not silently substitute unrelated repository notices or assume that a missing notice means none is required.
- Prepare a versioned, hash-bound inventory of the applicable full texts. Include readable copies in both packages, plus an executable-carried copy so an executable-only portable upgrade delivers current information. No new network dependency for reading licenses. Verify that package copies and embedded resources correspond to the same reviewed inventory; reject missing, stale or mismatching evidence.
- Review installer license presentation, pre-download release terms, downstream distributor obligations, portable first-run and upgrade agreement behavior with qualified legal review where necessary. Section 3 includes indemnity and end-user/distributor agreement requirements; do not assume public direct GitHub downloads plus a first-run dialog suffice. Preserve mandatory local-law and open-source rights. No legal agreement, acceptance wording or consent storage adopted yet. No agreement on behalf of users or the maintainer.
- After the agreement design is reviewed, keep any acceptance local, explicit, version/hash-bound to the applicable terms and independent per installed/portable data location. No prechecked acceptance, no automatic consent, no collection of personal information, no network transmission of acceptance. Declining must not start downloads, tool setup or queue processing, or destroy existing data. Verify initial run, restart, changed terms and upgrade from v0.4.0; preserve existing update recovery constraints. This is a proposed technical design, not legal clearance.
- Update About, README, HELP, package manifests/preflight and release instructions coherently. Validate final exact-head CI, signed artifacts, actual installed and portable payloads, licenses/notices and applicable agreement behavior. The previous 16/16 local smoke checks remain historical evidence, not acceptance of revised packages.

The build-input capture is the first implementation step only. Packaging, embedded texts and agreement behavior remain pending exact inventory and legal review. No runtime patch, application license, updater extraction policy, download workflow or release authorization change. #91 and #118 remain open.

### Technical notice distribution implementation

At the 10.0.15 baseline, three upstream files were matched byte-for-byte to the observed local NuGet cache after CRLF conversion: NETCore license, NETCore notices and WindowsDesktop license (the last matches the WinForms source license). The WinForms third-party notice is a supplementary version-tag source copy; no standalone host or Desktop notice was found locally. See the versioned provenance inventory in `licenses/dotnet-10.0.15/README.txt`. Git attributes preserve these bytes; the packaging helper enforces the reviewed SHA-256 values.

Both packages now carry the partial inventory in dotnet-licenses, and the executable embeds the same source files with offline About access. The build rejects changed reviewed runtime pack identities/versions or host path version at publish; it does not pin or install an older runtime. A local build evidence stamp binds the built/signed executable hash to the source file hashes. It is not a third-party attestation or byte-level proof of embedded resources. Package preflight validates sources, the stamp and portable archive contents/hashes. The installer payload and actual embedded resources must still be inspected locally. A new deterministic fixture test covers missing, stale and changed source/build evidence without running any fixture executable.

The official Microsoft Library License full text and downstream agreement/distribution design, static host notice coverage, privacy/legal review and final signed package tests remain pending. The installer still uses the application's existing MIT LicenseFile; this is deliberately not represented as a Microsoft agreement. No consent flow or updater extraction policy has been changed. Do not publish this partial correction. The release gate remains open.


### Remaining Microsoft terms — decision review (2026-12-01)

CI at `36a2ce18e7aef26b7e4d920538579b6a0b3c03a9` passed (run [46717409952](https://github.com/Zeekroket/Media-M8/actions/runs/46717409952)): 128/128 application regressions, 8/8 build preflight tests, 9/9 runtime license checks, zero compile warnings/errors, both unsigned packages and Windows PowerShell 5.1 portable package checks. This is not signed-artifact, actual installed-payload, GUI or legal acceptance.

The linked [Microsoft .NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) was reviewed against the [Windows licensing information](https://github.com/dotnet/core/blob/main/license-information-windows.md). Section 3 permits distribution of the object code as part of an application subject to its conditions. It requires downstream distributor and end-user agreement protecting the code at least as strongly, and imposes a defense/indemnity obligation on the distributing developer (with the stated exception for claims solely based on unmodified distributable code). It does not explicitly prescribe a pre-download click or a particular consent UI. Do not treat that absence as confirmation that a post-download dialog is sufficient. Preserve applicable statutory consumer/open-source rights and observe the restrictions on standalone redistribution, Microsoft branding, notices and export. The current MIT source license stays separate.

Important source discrepancy: the official runtime repository at v10.0.15 contains [src/installer/pkg/LICENSE-MSFT.TXT](https://github.com/dotnet/runtime/blob/v10.0.15/src/installer/pkg/LICENSE-MSFT.TXT), blob c69e3631ee3c942df5751003abd6f6b7051f09a2. Although headed Microsoft .NET Library, its text differs materially from the license page linked by the Windows guidance, including indemnity wording and section numbering. It is not established that this older installer template governs the exact shipped Windows single-file host. Do not substitute it for the linked terms or merge the texts into an invented agreement. Obtain clarification of the applicable full text and any host-specific notices from Microsoft/qualified counsel before adopting it.

Section 4 and Windows guidance: Microsoft identifies Windows Error Reporting as the reason for the separate single-file runtime licensing. README and HELP now disclose possible Windows-managed crash reporting and link the Microsoft privacy statement and official WER guidance. No Windows settings, runtime telemetry switches, app data processing or network behavior changed. No comprehensive privacy or network audit inferred.

Proposed acceptance design (pending reviewed terms): include exact unmodified applicable terms with both packages and in the executable's offline viewer; present the reviewed terms before normal application use (including fresh portable launches and upgrades with new terms), with explicit affirmative acceptance and a non-destructive decline path. Bind the stored local record to the terms digest; no automatic assent, no transmission of consent, no unnecessary personal data. Installer presentation must match the applicable terms; installer assent must not be silently inferred from an old MIT-only installer. Preserve helper recovery and avoid blocking recovery with an unreviewed consent gate. Review the direct GitHub Releases download/redistribution path, including downstream distributors. The current installer still displays only the app MIT license and is not sufficient evidence for this requirement.

Concrete decision required from the maintainer after clarification/review: retain self-contained with the applicable redistribution obligations, including the developer's indemnity exposure, or explicitly reconsider the distribution model if those obligations are unacceptable. Technical approval does not constitute legal assent. No agreement screen, new restrictive end-user terms, waiver, release or change of model approved by this review. #118 and #91 remain open.
