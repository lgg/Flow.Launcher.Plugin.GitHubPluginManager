# Changelog

## 1.6.4

- Share bounded raw release metadata across commands, filters and architecture; fetch up to 100 releases in one request. Reuse 30-minute release and 24-hour repository caches, immutable profile object caches, cached not-found results and conditional ETags. Serialize API requests and respect polling floors.
- Pause REST requests on primary and secondary rate-limit responses, honor reset and Retry-After headers, persist cooldown across restarts and reserve quota for manual actions. Optional background release scans run at most once per 24 hours across restarts and skip pinned sources. Public ZIPs use direct downloads; authenticated asset requests are used only when needed.
- Add local-only API request/cache/quota statistics in Settings and `ghpm api`, without extra API calls.
- Add global previous-version backup retention and per-repository override. Reuse a verified release archive as a recovery backup when it exactly matches the current installation. Opted-out operations retain required recovery data until verified completion, then discard unreferenced previous-version archives while preserving the current release receipt.
- Add independent notification preferences, with intermediate progress, successful release review, source changes and recovery toasts disabled by default. Keep errors and confirmations visible; progress remains available in `ghpm status`.

## 1.6.3

- Configure independent GitHub package inactivity and total transfer timeouts in Settings (defaults: 5 and 10 minutes, respectively). Inactivity resets only on received bytes; the total limit includes response headers and redirects and never resets. Changes apply to the next transfer.
- Remove competing five-minute package-download deadlines and the hidden HTTP response-header deadline. Keep separate digest and preparation budgets, caller cancellation and partial-file cleanup.
- Report actual byte progress, time without data and elapsed time against configured limits in `ghpm status`. Store the preferences locally without changing portable profiles.
- Cover migration, persistence, invalid values, slow continuous transfers, initial/midstream stalls, total deadline and caller cancellation.

## 1.6.2

- Report package download progress, digest verification, archive validation, backup, installation and staged-file verification separately. Use `ghpm status` for current or last operation details.
- Fail a download that makes no progress for 30 seconds; remove partial downloads and use asynchronous file writes. The manager's public self-update asset uses the public download route even with a GitHub token configured.
- Preserve already canonical ZIPs byte-for-byte instead of recompressing them, including backups; validate all payloads and keep recovery checks intact.
- Honor cancellation during package preparation and backup verification; give download and preparation separate time budgets.
- Add stalled-stream, canonical archive, public download and self-update stage regressions.

## 1.6.1

- Run post-restart recovery and label verification on workers, track startup work through shutdown, and wait asynchronously for the transaction gate.
- Validate canonical recovery archives without recompressing them; compare payload bytes in bounded reusable buffers, avoid redundant decompression for loaded targets, and cancel startup checks during shutdown.
- Move installation and manager workspace mutations off the interface thread; dispatch only UI progress and description updates.
- Keep source-store readers responsive during durable journal writes and add a gated startup responsiveness regression.

## 1.6.0

- Open the Plugins workspace with one lightweight local inventory pass; defer GitHub repository discovery until requested.
- Share concurrent metadata-only inventory reads across launcher browsing, filters and the graphical manager. Cancel obsolete readers independently without repeating package hashing.
- Use last known verification labels for browsing and release overviews; retain selected-package and operation verification.
- Avoid full label refreshes when changing release policy in the graphical manager.
- Run saved archive verification, backup digests and receipt/journal hashing on worker threads rather than the interface thread.
- Add concurrency, cancellation and locked-archive browsing regressions.

## 1.5.9

- Separate computed verification presentation from release-review input identity so discovering a changed package does not invalidate its own review.
- Keep release-policy commands independent of installed-file checks, avoid full label refreshes after policy changes, and move review preparation off the launcher thread.
- Persist an explicit diagnostic policy for new backups; omit bounded runtime logs while preserving known package members and manifest-declared executable/icon files. Legacy backups retain exact comparison semantics.
- List corrupt native recovery journals as separate diagnostics without hiding valid operations or modifying damaged journals.
- Clarify archive verification comments and add focused core/host regressions for these scenarios.

## 1.5.8

- Persist original-backup recovery intent for GitHub and native Store updates before installation; resume in the saved direction and verify the original after restart.
- Share absence checks across initial installation, cancellation, and recovery; report nonempty or linked directories of unknown identity without deleting them.
- Include related plugin binding revisions and catalog candidates in launcher review validity.
- Separate bounded display verification evidence from strict package checks; independently validate permitted unpackaged diagnostic logs while retaining full archive and payload checks for operations.
- Finalize all installation, update, replacement and rollback journals only after verifying the loaded target; share startup and resume verification, including interruptions before saving the restart flag.
- Isolate corrupt native journals during reconciliation and snapshot native catalog metadata for profile previews; scope inspected profile manifests to the credential generation.
- Add regressions for interrupted original recovery and installation, relocated or unidentified directories, changed bindings/catalog candidates, and diagnostic log stamps.

## 1.5.7

- Persist offline rollback direction before any rollback writes and refuse applying in the opposite direction after interruption.
- Keep GitHub and native forward-update journals through restart; finalize only after verifying the loaded target and old-directory cleanup.
- Guard replacement, rollback and backup recovery against unloaded conflicting package directories; preserve compatibility with existing journals.
- Include relevant local host state in review validity and reuse cached release selections when rebuilding local results, including pinned releases.
- Invalidate and refresh package verification by directory rather than rescanning every plugin on each filesystem event; scope single-source inventory reads.
- Respect profile installation and version constraints when offering recovery of a saved native operation.
- Model Flow's deferred deletion marker and cleanup failure in host regression tests.

## 1.5.6

- Refresh open Flow Launcher result rows when release review starts, succeeds, fails or becomes stale via `IResultUpdated`, without replacing unrelated queries.
- Scope single-source review cache validity to the reviewed repository and credentials; ignore unrelated preferences and source edits.
- Revalidate installed package receipts and invalidate verification when installed files change; move inventory verification off the UI thread.
- Journal first GitHub installations and native Store installations/updates; verify staged files after host success and retain recovery state on partial failures.
- Guard old/new package directories during cancel, resume and backup recovery; add native Store recovery commands without creating GitHub bindings.
- Check offline settings immediately before replacement, read back written bytes and verify all targets before finalizing the journal.
- Add regression coverage for live result events, changed queries, first-install and native recovery, and external settings drift.

## 1.5.5

- Verify installed package directory contents, excluding only bounded UTF-8 diagnostic logs from release verification; compare backup contents exactly.
- Stage forward-update recovery before calling the host, restore the original binding on proven clean rejection, and preserve both packages and recovery state on partial failure.
- Invalidate launcher reviews on state/credential changes, notify explicitly when a refresh is needed, reject stale actions and keep completed results for five minutes from completion.
- Track new sources independently of installed-package label verification; separate adoption policy from notification preferences.
- Decode bounded portable raster icons using StbImageSharp in addition to structural validation.
- Reserve Flow's per-user startup mutex during offline settings apply/rollback, retaining process checks and recovery journals.
- Add regression coverage for clean and partial host failures, unexpected files, invalidated review results, decode failure and startup reservation.
- Separate recovery, profile planning, application and offline restore into focused manager components.

## 1.5.4

- Offer explicit source tracking and release review directly from install/update commands for untracked repositories.
- Move remote launcher checks behind explicit actions, show progress and review/retry notifications, coalesce duplicate requests and retain results briefly without tying them to search cancellation.
- Report GitHub release timeouts clearly and notify when package download/validation begins.
- Cover nonblocking review, request deduplication, cached outcomes, retries and actionable timeout diagnostics in host-contract tests.

## 1.5.3

- Migrate Web Searches custom raster icons and Runner Reborn managed PNG icons with exact plugin identity, path and format validation.
- Warn about referenced icons missing from a portable bundle.
- Export and apply only the manager's safe notification and native-label preferences, without copying credentials or internal state.
- Classify backup copies explicitly, preserve detailed exclusion reasons and verify icon ZIP/offline restore and rollback.

## 1.5.2

- Use self-contained text-based profile tab templates instead of inherited host icon glyphs.
- Show a resizable inline file list with individual export decisions, file sizes and exclusion reasons.
- Separate selected/available counts from excluded entries and identify unscanned folders.
- Review included and omitted plugins and settings before saving a profile.
- Include the MIT license in published plugin packages.

## 1.5.1

- Automatically discover eligible plugin settings from the host-provided directory, with Available, Included, None, Restricted and Unavailable states.
- Add bulk inclusion, individual file checkboxes, folder location/opening and selected-file previews; retain unchanged selections across rescans.
- Detect custom adapters automatically, accept UTF-8 BOM settings, reject linked, oversized, sensitive and history data, and revalidate hashes before export.
- Allow explicitly selected settings for already installed manual-source plugins without installing or updating their binaries.
- Add discovery, stale-file, directory identity and WPF regression coverage.

## 1.5.0

- Portable JSON and ZIP profiles for mixed native Store and GitHub setups, including tracked sources, explicit management intent and release tag pins.
- Public/private GitHub profile inputs pinned to a Git commit, bounded file validation and profile inheritance for device overrides.
- Profiles workspace with import/comparison, selected apply, saved references, export, progress and resumable application.
- Exact plugin ID and actual package version validation; preserve existing source bindings and never remove or downgrade automatically.
- Selected JSON settings migration, validated adapters for Runner Reborn, Window Manager and Web Search, keyword review, and offline enabled-state/settings restore with backup, resume and rollback.
- Regression tests for mixed deployment, profile parsing, private Git reads and offline transactions.

## 1.4.3

- Classify loaded plugins individually: Built-in, External, Duplicate ID, Linked directory, Invalid ID or Unavailable; never conflate restrictions.
- Ignore repeated references to the same host metadata, handle trailing directory separators, and consistently block ambiguous or unsafe plugin mutations.
- Show real operation failures in the workspace, retain discovery diagnostics, and harden release cache, credential and recovery state handling.
- Extend host-contract regression coverage for classification and operation errors.

## 1.4.2

- Adopt already installed plugins without reinstalling or requiring a newer release, including already-bound sources.
- Verify exact matching local release files; explicitly distinguish adopted builds whose provenance is unverified.
- Add separate Managed filter, adoption actions in the workspace and launcher, and regression tests.

## 1.4.1

- Show explicit installed, managed, bound, bind-required, unknown, missing and recovery states in launcher source lists.
- Add explicit bind-only action for installed plugins, including unbound fork sources; verify the ZIP ID and require confirmation without changing files.
- Align manager workspace and update-list statuses and add binding regression tests.

## 1.4.0

- Redesign the manager as a resizable list/details workspace with separate settings, contextual actions and visible release statuses.
- Center and constrain the native window to the cursor monitor work area, including negative monitor coordinates and mixed DPI.
- Visually separate native tracked and managed descriptions using square brackets.

## 1.3.0

- Add visual plugin inventory, source and release actions in settings and a standalone manager window.
- Detect GitHub forks using repository metadata and display catalog source differences.
- Import installed sources after release package ID validation, without reinstalling.
- Add reversible native description annotations, distinguishing tracked sources from verified manager-installed packages.
- Persist release receipts and verify installed payloads; preserve numeric versions and original manifests.
- Add per-source filters, GUI update and recovery actions, and inventory/provenance regression tests.

## 1.2.0

- Register the manager's own official repository on startup; support direct self-update from settings, ghpm self and batch updates.
- Add native WPF settings with dynamic Flow Launcher theme resources, masked PAT input and verification/removal actions.
- Store GitHub PATs separately with Windows DPAPI current-user encryption.
- Support private releases through authenticated asset API downloads and strip authorization on CDN redirects.
- Isolate release caches across credential changes and improve permission error messages.
- Add regression coverage for credential lifecycle, private assets, redirect safety, self-update and settings theme resources.

## 1.1.0

- Correct release pagination and isolate cached selections by release channel, architecture and asset filter.
- Clean up failed downloads, enforce declared download length and strengthen ZIP and manifest validation.
- Preserve empty directories in packages and backups; reject Windows device aliases and conflicting path casing.
- Validate persistent archive references before use and compare actual installed bytes for interrupted recovery.
- Support rollback between different builds of the same version and recovery of the original backup with `ghpm recover`.
- Retry interrupted removal only if the installed files match the saved original package.
- Keep background checks from blocking explicit operations; release network resources on disposal.
- Improve command argument validation, failure reporting and public documentation.
- Publish a stable ZIP filename and extend core and host-contract regression coverage.

## 1.0.0

- Track public GitHub repositories and inspect Releases.
- Numeric version status, stable/prerelease channels, ZIP architecture and regex filtering.
- Explicit installation, update and source binding using Flow Launcher APIs.
- Batch updates and opt-in update notifications.
- Validated backup ZIPs, persistent rollback/replacement journal and resume workflow.
- ZIP path and size checks, manifest identity checks, download size/digest verification.
- Automated core regression suite and validated release workflow.
