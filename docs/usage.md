# Usage guide

The default action keyword is `ghpm`. You can change it in Flow Launcher settings. Repository URLs must refer to GitHub repositories, not individual files or release pages.

## Commands

| Command | Purpose |
| --- | --- |
| ghpm | Command menu |
| ghpm gui | Open the visual manager |
| ghpm export | Open portable profile export and discover available settings |
| ghpm profile | Open profile import and comparison |
| ghpm profile import | Open profile import |
| ghpm profile check | Open comparison and reload the current source if a profile is already loaded |
| ghpm profile apply | Open import/compare; apply selected actions explicitly in the UI |
| ghpm profile resume | Resume the last profile application |
| ghpm profile saved | Open saved profile references |
| ghpm installed [search] | List all loaded plugins |
| ghpm forks [search] | Scan repository metadata and list confirmed GitHub forks |
| ghpm untracked [search] | List untracked installed user plugins |
| ghpm import owner/repo | Verify a release ZIP ID and explicitly bind a local plugin |
| ghpm import all | Review candidates, verify unique release ZIPs, import sources without installing |
| ghpm self | Check and install a newer version of GitHub Plugin Manager itself |
| ghpm add owner/repo | Track a repository, without installing code |
| ghpm list [search] | List sources and installed versions |
| ghpm source owner/repo | Inspect latest matching release, choose ZIP, manage source |
| ghpm install owner/repo | Track if needed, check releases, then review and choose a package |
| ghpm update owner/repo | Track if needed, check releases, then choose a release ZIP |
| ghpm updates | Select to check all sources (five-minute release cache) |
| ghpm check | Conditionally revalidate releases (respects polling limits) |
| ghpm api | Show local API request counts, cache hits, quota and cooldown |
| ghpm update all | Update tracked, bound, installed plugins with one unambiguous newer ZIP |
| ghpm prerelease owner/repo on/off | Opt in/out of beta and prerelease tags per source |
| ghpm asset owner/repo REGEX | Filter ZIP filenames using a case-insensitive regular expression |
| ghpm asset owner/repo clear | Clear the filter |
| ghpm version owner/repo TAG | Pin an exact release tag; use latest to clear |
| ghpm bind owner/repo | Verify and link an installed plugin without reinstalling |
| ghpm adopt owner/repo | Accept an installed build for future managed updates |
| ghpm replace owner/repo | Explicitly replace with an equal/older fork release |
| ghpm rollback owner/repo | Restore the last saved package, including a different build with the same version |
| ghpm resume owner/repo | Install the staged replacement/rollback after restarting |
| ghpm recover owner/repo | Restore the original backup if the current plugin was removed and the pending installation cannot finish |
| ghpm cancel owner/repo | Clear a pending operation only when the original state is intact and no conflicting target remains |
| ghpm native-resume [ID] | List or resume a pending native Store package operation |
| ghpm native-cancel [ID] | Cancel a native operation only when its original state is intact |
| ghpm native-recover [ID] | Restore a native backup when both old and new directories are absent |
| ghpm remove owner/repo | Stop tracking, keep installed plugin and backups |
| ghpm releases owner/repo | Open release notes in the browser |
| ghpm watch on/off | Enable or disable optional update notifications (at most once per 24 hours, across restarts) |
| ghpm backups | Open the local archive directory |
| ghpm restart | Save settings and restart Flow Launcher |

Example asset filter: **^Window[ ._-]Manager-.*\.zip$**. With multiple matching ZIPs, manual selection is available; batch updates skip ambiguous assets instead of guessing. Draft releases, incompatible explicit OS/architecture markers, oversized ZIPs and prerelease tags (unless opted in) are excluded. The scan covers up to 90 recent releases and returns the newest published release matching the filter.

## Inventory and native plugin labels

The inventory reads Flow's public plugin list and cached store manifest. It uses the local Website (or a unique catalog source if the website is absent) as a candidate, while an existing binding takes precedence. It does not infer a fork merely from the owner's name. GitHub's fork, parent and source metadata describe the repository, not the origin of the installed DLL. Access errors are shown as unknown, not as proof that a repository is not a fork. A different catalog source is shown for comparison. An explicit non-GitHub website is not silently overridden.

Importing requires a compatible release ZIP whose plugin.json ID exactly matches the local plugin, plus confirmation. Batch import skips ambiguous packages and errors. Import never installs or overwrites plugin files. It only creates a tracking binding.

Use `ghpm gui` for the Plugins workspace: the window opens with one lightweight local inventory pass, without automatically scanning GitHub or waiting for package verification. Select **Scan GitHub sources** explicitly to discover repository and fork metadata. Search/filter the list, select a plugin, check its release, then choose a ZIP and the appropriate action. Batch checks show results per row. Advanced actions are grouped separately; Settings contains authentication, notifications and backups.

The description annotation uses `[Tracked by GitHub Plugin Manager]` or `[Managed by GitHub Plugin Manager]`. It is enabled by default and can be disabled in settings. Tracked means a source is bound; Managed means a retained release package matches the loaded directory, or the user explicitly adopted the installed build for future updates. Adopted builds without a verified match use a separate unverified annotation. Old bindings are not silently adopted. A rollback to a local backup clears release provenance, while a replacement from a verified GitHub release retains it. Verification checks the saved ZIP SHA-256, every expected file and the installed directory tree. Unexpected files and directories invalidate verification except bounded UTF-8 diagnostic `logs/*.log` files (not binary files or links). Before removing an original package, recovery verifies every archived file. Legacy backups still require exact tree matching; new backups record whether additional bounded diagnostic logs are permitted. Runtime diagnostics may be omitted from new backups, but known release entries and the manifest-declared executable and icon are always preserved. After restart, loaded-package verification permits only the same narrowly bounded extra diagnostic logs as release verification; any archived logs must still match. The retained ZIPs are local archives and may contain private binaries. No changes are made to plugin.json, version, DLL or Flow Launcher files.

The manager rechecks saved package receipts in background label checks and explicit source reviews, and watches installed package directories for changes. Ordinary inventory reads use the last known verification result. Flow's description property does not notify existing WPF bindings when changed. Reopening settings or restarting may be required to see an updated annotation. This feature does not inject controls, modify native templates, or patch the launcher. Disabling restores the original description in memory where the annotation is still intact.

## GitHub authentication

In Flow Launcher Settings → Plugins → GitHub Plugin Manager, enter a personal access token in the masked field and choose Verify and save. The account is verified through the GitHub API before replacing the current credential. The stored token is not displayed again. Remove token returns the manager to anonymous access and clears cached authenticated release selections.

Use a fine-grained PAT restricted to the required repositories with Contents: Read (Metadata is included by GitHub). For a classic PAT, private repositories generally require the broad repo scope; prefer fine-grained tokens. Organization rules, SSO and approvals may limit access. A valid account token does not guarantee access to every repository.

The manager uses the asset ID and application/octet-stream for authenticated release downloads. It supports both direct binary responses and signed redirects. Authorization is sent only to api.github.com, never to the asset CDN. The token is stored separately from sources.json, encrypted with Windows DPAPI CurrentUser. It cannot be decrypted by another Windows account; re-enter it after moving profiles if needed. Other programs running as your Windows account may be able to access it. Revoke a compromised token in GitHub settings. Backups of private plugin binaries are ordinary local ZIPs, not encrypted archives.

## Self-update

The official manager source is registered automatically on first startup and after upgrading from older versions. It cannot be untracked or replaced by another repository sharing its ID. Run ghpm self, use the settings button, or include it in ghpm update all. Normal updates use Flow's native installer, preserve data and require a restart. No code is installed without explicit approval of an update action. Self-downgrade is not supported while the manager is running; its backup can be used manually.

## Forks and recovery

A source is pinned to the ID read from its selected package. If the ID is already bound to another source, untrack the old source first. A newer fork build can replace the installed plugin through the normal update API. If the installed version is equal or newer, selecting Install / Update offers adoption without replacing the installed build. Use `ghpm adopt owner/repo` for adoption even when a newer release exists. To actually install that equal/older fork, explicitly use **ghpm replace owner/repo**.

Flow Launcher rejects installing an equal/older numeric version over an installed one. This manager uses its supported uninstall/install APIs rather than modifying loaded DLLs. Replacement/rollback therefore requires two restarts:

1. Select the explicit replace or rollback action. The manager validates the package and saves the previous binary ZIP and a persistent journal before requesting removal of the old version (plugin data files are not deleted).
2. Restart Flow Launcher, then run **ghpm resume owner/repo**. The saved package is revalidated and installed.
3. Restart to load it.

If interrupted, the journal and ZIP remain available. Run ghpm resume again: the manager checks the actual installed payload, retries removal only when it matches the verified original backup, or finishes recovery if the desired package is already installed. If the plugin has already been removed and the pending package cannot be installed, run ghpm recover owner/repo to restore the original backup instead. First installations and forward updates stage a journal before calling Flow's native API. A clean rejection restores the original binding; a partial or uncertain failure keeps the validated new package, original backup when applicable, and pending operation. Successful host responses are checked against the actual staged files. Use `ghpm resume owner/repo` after restarting; conflicting old/new folders must be resolved first rather than deleted automatically. `ghpm cancel` restores the previous binding only when the original installation is proven intact and no new directory exists. Untracking is blocked during a pending operation. The manager itself supports forward updates, but cannot uninstall itself for rollback/replacement; its backup ZIP is available for manual recovery.

A normal update uses the host's supported update API and leaves the plugin's separate settings directory intact. The explicit uninstall/install flow used for replacement and rollback preserves the separate plugin data files, but Flow may reset host-level action keywords or enabled/disabled state; check these after reinstall. The binary backup is not a snapshot of settings; a plugin that changes its settings schema may require manual migration on downgrade. Backups and pending archives are kept locally in the manager's settings directory; previous versions are retained by default. Configure retention in Settings or per repository. Existing historical archives may be manually removed when no operation references them.

**Important:** the manager's source binding applies to its own actions, not the native store's update policy. Flow Launcher can still offer updates from the official store for the same ID. Do not use the store to update a fork managed here; disable native automatic plugin updates if they would replace your fork. This plugin does not change host-wide update settings.

## Security and limitations

- Only explicit actions install or modify plugins. Automatic notifications are off by default; enabling them never installs code.
- Public repositories work anonymously. Private repositories require a PAT with appropriate access. Metadata uses the configured token, with credential-isolated caches and conditional ETags. Ordinary public package downloads do not consume REST requests; if public access is denied and a token is available, the manager uses the authenticated asset API. HTTP failures are surfaced separately from no releases.
- Release lists are fetched in a single bounded page (up to 100 releases) and shared across source filters, architecture and commands for 30 minutes. Repository identities are cached for 24 hours; profile trees/blobs are cached by immutable object ID. Forced checks respect a minimum 15-second interval and any longer GitHub polling header. Repeated missing resources are cached for five minutes. Requests are serialized and conditional responses reuse the existing body.
- API quota comes from response headers, not additional polling. `ghpm api` and the Settings statistics show session counts, remaining quota, reset and any active cooldown. Rate-limit responses block further REST requests until the indicated reset or Retry-After (with exponential backoff for secondary limits). Cooldown and the optional 24-hour background scan cadence persist across restarts. Background checks stop when quota is low and skip pinned sources. Metadata caches are in memory and never exported.
- Downloads are restricted to the selected repository's GitHub Release URLs, its authenticated asset API, and GitHub's release asset hosts. Size and published SHA-256 digest are verified when a digest is provided. A digest is not a signature or proof that the publisher is trustworthy.
- ZIPs are validated and normalized before passing them to Flow: one manifest, safe paths, no traversal/links/device names/duplicate entries, bounded expanded bytes, expected plugin executable and icon, numeric manifest version and stable ID. A single wrapper folder is accepted.
- The manager never edits loaded plugin DLLs, never installs, updates or replaces built-in plugin binaries, refuses target-folder collisions and redirected user plugin directories, and refuses duplicate bindings.
- Plugin code is trusted only by the user. Inspect the repository, release and manifest before approving it. Backups protect binary files; they are not a full system snapshot.
- Flow's native installer controls minimum host version prompts, final filesystem installation and settings. If it refuses installation, the manager reports the error and retains backups.


## Binding existing installations

`ghpm list` checks local metadata without downloading releases. A matching repository URL is a candidate, not package-ID proof. A source without a known ID or local match is labelled Not bound / installation unknown, not Not installed. Select Bind required or run `ghpm bind owner/repo`, choose a ZIP and confirm its verified installed ID. Binding never installs or updates, even if the release is newer. A fork may have a different URL from the installed plugin; explicit bind can match its package ID. A plugin already linked to another source must be untracked there first.

## Managed inventory filter

Tracked includes all tracked sources. Managed includes verified and explicitly adopted installed plugins. Select Take under management after choosing a release ZIP, or run `ghpm adopt owner/repo`. A matching package is retained for verification; otherwise the installed build is explicitly unverified and future updates use the selected source. No installed files are modified by adoption.

## Restricted local plugins

Built-in means a known Flow Launcher built-in ID. External means the loaded directory is outside the supported user plugin folder. Duplicate ID means distinct loaded host metadata records share an ID; it does not imply two installed folders. Linked directory, Invalid ID and Unavailable indicate separate safety restrictions. The detail pane explains the reason. The manager does not modify restricted plugins.

## Portable profiles

See [the profile guide](profiles.md) for JSON/ZIP export, private GitHub inputs, native Store installation, inheritance, explicit sync, settings adapters, offline restore and rollback. `ghpm import` continues to mean import of local GitHub source candidates; use `ghpm profile import` for a configuration file. `ghpm version owner/repo TAG` pins a release tag; `latest` clears it. The standalone Profiles tab exposes all reviewed operations.

### Launcher release checks

`ghpm install owner/repo` and `ghpm update owner/repo` immediately offer a check action; for an untracked repository they offer **Track and check**. Select the result to start the request. The open launcher shows the in-flight status and automatically replaces it with package choices or a retryable error using Flow's supported result-update event. If release-review notifications are enabled, a completion notification offers **Review results**; errors still offer **Review / retry**. Re-entering the same command is not required. Checks are not cancelled by typing a new query; duplicate checks are coalesced, and completed results are kept for five minutes from completion. If the reviewed source or credentials change during a check, the manager reports that a refresh is needed and refuses stale package actions. Changing unrelated repositories or notification preferences does not invalidate a single-source check; aggregate checks depend on all source records. Choose **Check again** to revalidate, subject to the polling floor and API cooldown. `ghpm source`, `ghpm updates`, `ghpm check`, `ghpm forks` and single-candidate `ghpm import` use the same explicit review flow. Installing or updating always requires choosing a release package; tracking/checking alone does not install code. Package operations report download, digest verification, ZIP validation, backup, native installation and staged-file verification separately. Use `ghpm status` for the latest progress and stage timestamps. In **Settings → Download timeouts**, set the no-incoming-data and total-download limits independently (defaults 5 and 10 minutes; whole minutes 1–120, inactivity ≤ total). The first timer resets on each received payload chunk, including during very slow transfers; the second runs from the beginning of the request, including redirects and headers. `ghpm status` shows bytes, inactivity and elapsed time on each query. A failed transfer removes its partial file and reports which limit expired. Settings are local, persist across restarts and apply to subsequent GitHub release downloads, including binding, adoption, imports, profile checks and self-update. Native Flow Store downloads use the host's separate network path. Digest verification and package preparation retain their independent limits. Already canonical archives are validated without recompression.

### Finalizing packages after restart

A successful GitHub installation, update, replacement or rollback retains its journal until background verification confirms the loaded target and removal of conflicting directories. Flow remains available while verification runs; conflicting manager mutations are refused while the transaction gate is held. Recovery does not recompress saved archives. The same verification is used by startup and explicit resume, even if an interruption prevented the final restart flag from being saved. Startup reconciliation never installs or removes a package automatically. If automatic reconciliation cannot prove cleanup, `ghpm resume owner/repo` reports the conflict; do not delete arbitrary directories. Replacement and rollback also inspect both known directories and other readable manifests with the same ID before changing files. A previously completed review whose local plugin state changes offers **Refresh local results**, reusing the cached GitHub release when available; **Check again** conditionally revalidates the network selection, respecting the polling floor.

### Recovery intent and display verification

If `ghpm recover owner/repo` selects the original backup of a failed forward update, that direction is written to the journal before the host installer runs. `ghpm resume owner/repo` continues restoring the original, not the failed new version; cancellation is disabled after selecting this direction. The journal finalizes only after the loaded original matches the saved backup. Installation, cancellation and recovery use the same absence check. Nonempty directories with missing, malformed, oversized or ambiguous manifests and linked directories have unknown identity; the manager reports them and refuses to proceed instead of assuming they are unrelated. Inspect the reported folder in Flow Launcher before resolving the conflict; the manager never deletes it automatically.

Single-source reviews also depend on local candidate bindings and relevant catalog URLs. Binding a candidate elsewhere (including changing and restoring a binding) invalidates its old review without changing the GitHub release cache.

Inventory and native labels may reuse a successful content verification for up to 30 seconds only when the package watcher is active and archive/file metadata stamps still match. File changes and watcher overflow invalidate affected evidence. If the saved ZIP contains no `logs` entries, permitted `logs/*.log` changes can revalidate the diagnostic policy without rehashing the unchanged executable payload. Packaged logs remain part of the checked payload. This is a bounded display optimization, not a guarantee against undetected same-metadata changes; install, adoption, update and recovery checks still verify archive digests and actual payload bytes.

### Responsive release-policy commands

`ghpm version`, `ghpm prerelease`, `ghpm asset`, and `ghpm releases` list saved sources without hashing plugin files or querying the native catalog. Saving a release policy does not trigger a full label refresh. Other source pickers use the already calculated verification label, while an explicit source review or package operation performs its required checks in the background. A review's computed display status is separate from its input identity, so discovering a modified package does not invalidate its own result. Later local changes can still require a local refresh. Native recovery lists display unreadable journals as diagnostic rows alongside valid operations; invalid journals remain untouched and direct recovery of their IDs still fails closed.

### Lightweight inventory browsing

`ghpm list`, `installed`, `untracked`, source pickers, release overview and the graphical inventory use local metadata and last known verification labels, not repeated ZIP/DLL hashing. Concurrent requests share one in-flight inventory scan, and cancellation of an obsolete query does not cancel other readers. The background label refresh and explicit source reviews still verify package contents; install, update and recovery retain strict verification. Archive digest calculations for recovery, backup creation and operation journals run on worker threads. Changing release policy in the graphical manager does not trigger a full label refresh.

### Backup retention and notification preferences

In **Settings → Backups and notifications**, enable or disable retaining previous-version backups globally. In the Plugins catalog, open **Source settings & advanced actions → Retain previous-version backups** and choose Use global setting, Always keep, or Do not keep. The override applies even when the global preference differs. The manager still saves or reuses the verified original package before mutation and retains it while a recovery journal exists. On verified successful completion, an opted-out operation clears the rollback reference and deletes only unreferenced archives from that operation; the current verified release receipt remains. For native Store profile updates, the global setting applies. Existing unrelated or manually retained historical archives are not retroactively deleted; failed, cancelled and ambiguous operations retain recovery evidence. Disabling retention removes the automatic previous-version rollback option after successful updates.

Notification categories are independent: check/install progress, successful release reviews, source/settings changes, installation ready/restart, recovery results and batch/no-update results. New release alerts have their own switch and are off by default. Intermediate progress, review success, source changes and recovery toasts are off by default; restart and batch result toasts are on. Errors and confirmation dialogs remain visible. `ghpm status` continues to show package progress regardless of popup settings. Host-generated Flow Launcher notifications are not controlled by the manager.
