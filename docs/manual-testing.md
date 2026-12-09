# Windows / Flow Launcher acceptance checklist

Run on a disposable Flow Launcher profile first, then on a normal profile. Do not test arbitrary untrusted packages. The automated test suite runs against the core library, fake HTTP handler and simulated host; it does not simulate the live Flow UI or native installer.

- Install the manager from its release ZIP in Flow Launcher 2.1.0+, restart, query ghpm and verify its icon/menu.
- Install or update a large disposable plugin, restart Flow and immediately type queries, open settings and switch applications while package verification is active. The launcher must remain responsive; a recovery journal must not clear before the exact payload and cleanup checks succeed. Repeat with multiple pending packages and a changed file, then restart again with the original content restored.
- Add a public fork with a packaged plugin.json, inspect the asset, approve and install, restart. Confirm the ID, version, action keyword and settings.
- Bind a repository for an installed plugin. Verify same-version binding does not overwrite files; newer releases appear in updates.
- Test the explicit replace flow against a disposable plugin with the same ID and numeric version. Restart, resume, restart. Ensure settings files remain and no duplicate plugin exists.
- Publish a newer fixture release. Update and verify the backup ZIP opens, installed version changes after restart, and settings are preserved.
- Roll back: prepare rollback, restart, resume, restart. Check the original version and retained settings. Interrupt before and after the first restart and verify the pending journal is still present. Test a failed uninstall, resume with the verified original, recover the original after removal, and roll back between equal-version builds with different bytes.
- Test an ambiguous release containing multiple compatible ZIPs, choose manually, then set a filename regex and verify batch behavior.
- Enable/disable prereleases and notification settings; confirm no automatic installs. Test unavailable network and API rate-limit errors.
- Test a mismatched plugin ID, a bad ZIP and an archive missing its executable. Verify no plugin installation occurs.
- Verify native store updates can still be offered for the same ID and the manager does not alter native update settings.
- Try updating multiple disposable tracked plugins and verify that the manager prompts once to restart. Self-update should be applied last.
- Test on a portable Flow profile; confirm paths and archives are under the actual profile, not a hardcoded AppData path.

- On a fresh profile verify the manager's own repository appears immediately under ghpm list. Test ghpm self against a newer released version and restart; verify token and source settings remain intact.
- In Flow settings, switch light → dark → light while the settings panel is open. Inspect text, masked input, caret, buttons, focus indicators, hover/disabled state and high-DPI layout.
- Use a dedicated test PAT with Contents: Read for a disposable private repository. Verify and save, install a release ZIP, update it, restart and verify the token remains configured. Remove the token and confirm private release checks fail without reusing cached results.
- Test invalid/expired tokens, missing repository permissions and organization approval. Verify the previous credential remains saved on failed verification and no token appears in messages, logs or sources.json.

- Open native Plugins after starting the manager. Check that tracked sources show [Tracked by GitHub Plugin Manager], and a manager-installed release shows [Managed by GitHub Plugin Manager] after restart. Expand/collapse, close and reopen settings; toggle the label setting and verify original descriptions return. Inspect plugin.json on disk and verify versions are unchanged.
- Open ghpm gui twice; only one standalone window should exist. Switch light/dark, resize at 125%/150% DPI, inspect list focus/selection, filters, token field and controls. Close the standalone window and reopen.
- Scan installed plugins, including built-ins, fork metadata, unavailable repositories, and a catalog mismatch. Import an already installed package and verify its original bytes are unchanged. Test a release with a different plugin ID and an ambiguous release; verify batch import skips or reports failures.
- Update a disposable plugin from the GUI; restart, verify managed receipt and label. Replace or modify its files externally and rescan; it must no longer be marked verified managed.

- Launch on each monitor (including left/above primary), at mixed 100%/150% DPI, with a top or side taskbar. Verify the entire caption is visible and the window fits the work area. Move the window partially outside the work area, invoke ghpm gui again, and verify recovery.
- Resize the manager from wide to narrow; inspect list/details reflow, independent scroll areas, keyboard focus, empty search, batch release results, and switching to Settings without losing the selection.

- Add an already-installed repository without binding, run ghpm list, confirm Bind required and installed version appear. Select it and verify bind-only does not install a newer ZIP. Add a different fork URL and verify unknown installation status until its package ID is checked. Confirm duplicate bindings are refused, missing plugins are not installed by bind, and restart/recovery states remain prominent.

- Bind a local plugin and then select Install / update with the same version. Accept adoption and verify no restart or installer call is needed. Verify matching files get the verified label, mismatched builds the adopted/unverified label, both appear in Managed, and tracking-only entries do not. Decline adoption and verify no state changes.

- Verify All shows independent Built-in, External, Duplicate ID (only when distinct loaded records share one ID), Unavailable and Linked directory states. Check details explain the restriction; repeated references to the same metadata must not be flagged duplicate. Confirm blocked plugins cannot be updated or replaced. Force an operation failure and verify the footer reports it rather than Ready.

- Export a mixed setup, include an explicitly selected settings file, import from local ZIP and a private GitHub profile, confirm native and GitHub source identity, repeat apply after restart, and inspect saved revisions. Test offline restore, resume, rollback, conflict handling and device-specific overrides. Confirm token/archives/history are not exported. See docs/profiles.md.

## Nonblocking launcher release review

- Type `ghpm install owner/repo` for an untracked public source. Expect an immediate Track and check action, not an empty or indefinitely loading result. Select it and verify tracking without installation.
- Enter `ghpm source owner/repo`, choose Check GitHub releases and leave the launcher open. The checking row must automatically become the release results (or an error/retry row) without retyping the command. Repeat for install/update and an untracked source. While a check is running, switch to another query; the completed result must not replace the new query. Returning through the notification or re-entering the original command should display the cached result.
- Select a large package and check `ghpm status` during downloading, verification, backup and native installation. Set both timeout values in Settings, reopen the panel and restart to verify persistence. Throttle a transfer to exceed the inactivity interval while bytes continue arriving; it must continue until completion or the total limit. Stall before the first byte and after partial transfer; verify a no-progress timeout and cleanup. Throttle beyond the total limit and verify a distinct timeout. Reconnect and retry; restore defaults (5 / 10 minutes). Confirm successful install/restart and that the manager can self-update with or without a saved token.
- Repeat for an existing tracked source and `ghpm update`. Disconnect GitHub or simulate a timeout: an actionable failure and retry action must appear; reconnect and retry. Multiple selections of an in-flight check must not start duplicate requests.

## Audit regression checklist

- Add an unexpected DLL, script, binary disguised as a log or linked directory to a verified plugin: its release verification must fail. A small UTF-8 `logs/runtime.log` is permitted; rollback comparison remains exact.
- Reject a newer package in Flow without filesystem changes: the prior source and receipt must remain unchanged. Simulate install-new/remove-old failure: keep the original and new ZIPs plus update journal; refuse cancellation with both directories present. After resolving the conflict, resume and verify the installed package.
- Change a source policy while a release check is running: expect an explicit refresh notification and no stale install action. Track a new source while verification of other installed packages is active: release checking must not wait for the label refresh.
- Verify a structurally plausible but undecodable raster is rejected. Test ordinary PNG, JPEG, GIF (including frames) and BMP import/export.
- During offline settings restore, attempt to start Flow: normal startup is refused while the helper holds the per-user mutex. After completion, Flow starts normally. If the host is detected, stop writes and retain the transaction journal.

## Live review and recovery regressions

- Configure an unrelated repository and toggle notifications: a completed single-source review must stay available. Change the reviewed source and confirm stale results cannot install a package.
- Refuse a first installation cleanly, then simulate a partially copied directory. Confirm a persistent journal and saved ZIP remain only for the uncertain failure; resume after resolving the conflict, or cancel only when the staged target is absent.
- For a native Store profile, exercise the same clean/partial update failure, restart, resume and backup recovery. Ensure no GitHub binding is created and neither recovery mode clears a journal while conflicting directories remain.
- Change a verified installed DLL and verify the status is invalidated even before an explicit label rescan. Reopen the native Plugins window if its description binding has not refreshed.
- Change a settings file after a staged replacement. Confirm readback detects the conflict, preserves the external change and does not mark the journal complete. Flow reads initial settings before its mutex; keep the host closed for the entire transaction.

## Restart and local cache regression cases

- Interrupt a multi-file offline rollback after the first file is restored. Apply must refuse the interrupted rollback; running rollback again completes it without overwriting conflicting external changes.
- Simulate Flow marking the old package for deletion (`NeedDelete.txt`) but failing to remove it at startup. Verify the journal remains pending for GitHub and native updates, and that replacement/rollback refuse an unloaded conflicting directory. After cleanup and restart, verify the journal finalizes.
- Change loaded plugin metadata without editing tracked sources. A single-source review offers Refresh local results and reuses a still-valid GitHub response; Check again forces a network refresh. Changes in unrelated package folders must not trigger verification of all tracked packages.
- Compare a profile that forbids installation or pins a different version while a native operation is pending. Recovery is not a profile action until its constraints are satisfied.

## Original recovery and display verification regressions (1.5.8)

- Stage a failed GitHub forward update, resolve the conflicting target and remove the unloaded original directory. Choose Recover original, then simulate an installer refusal or interruption before the restart flag is recorded. Reopen the manager and resume: only the saved original may be staged, and reconciliation must verify it after restart. Repeat with a native Store operation and confirm profile apply cannot reverse the saved intent.
- Move a partial first installation to a different directory while retaining its manifest. Cancel must refuse. Repeat with a nonempty directory containing a malformed manifest. No directories should be removed automatically; after resolving the conflict, resume/cancel can proceed.
- Review an unbound local candidate, bind it to a different tracked repository, and refresh. The old action must be invalid and the new result must show Bound elsewhere. Removing that binding or changing candidate catalog URLs must invalidate the result again.
- Use a verified package whose ZIP has no logs entries. Append valid UTF-8 logs and verify the inventory can retain its payload evidence; replace the log with binary data, a symlink or an oversized file and expect verification failure. Change a DLL, archive, or packaged log and verify that the display stamp no longer permits cached verification. Explicit package operations must still perform full checks. Measure CPU/disk activity under sustained logging on a real Flow installation.

- For every install/update/replace/rollback path, interrupt after the host stages the exact package but before the journal records AwaitingRestart. On restart, verify the loaded package and absence of conflicting folders; do not install or uninstall anything automatically. Corrupt the staged payload and verify the journal remains pending. Repeat for native installation and a separate corrupt native journal: other valid journals must still finalize.
- Change a native catalog object's download URL in place between preview and apply, keeping its ID/version unchanged. The reviewed action must require a new comparison and must not download or install the replacement URL.

## Review responsiveness and diagnostic backups (1.5.9)

- Open `ghpm version`, `prerelease`, and `asset` during a slow label verification. Selecting and saving policy must not wait for an inventory scan or issue a GitHub request. Leave the launcher open during `source`; results must replace the progress row, including when a changed package is first detected by the review itself.
- Append ordinary diagnostics during an interrupted GitHub or native update. Resume must accept changed permitted runtime logs while still checking all backed-up files. Verify a known packaged log and a binary file disguised as a log remain in the backup.
- Place an invalid native journal beside a valid one; each of the three native recovery commands must list both the valid action and the non-destructive diagnostic. Direct recovery of the corrupt entry must fail closed.
- On a real Flow installation, test large installed plugins (including Liquid Glass Pro) and sustained logging. If the UI hangs, collect Flow's diagnostic log and a process dump; the host-contract tests do not reproduce the real WPF/Windows rendering environment.

## Lightweight browsing and recovery responsiveness (1.6.0)

- Open the manager with a slow label refresh or a temporarily unavailable GitHub connection. Confirm the local list appears without waiting for either, and that GitHub repository discovery runs only after clicking Scan GitHub sources.
- Rapidly type and cancel list/installed queries while a local inventory read is pending. Confirm the active filters share that read, cancelled rows do not appear, and a locked saved ZIP does not block browsing. Explicit source verification and package operations must still validate the selected package.
- Resume, recover, cancel or roll back a large saved package. Confirm SHA-256 work does not occupy the interface thread; corrupted archives must still be rejected. Check that the release policy controls in the Plugins workspace do not initiate an unrelated package refresh.

- Check `ghpm api` before and after repeated source, install, update and GUI reviews. Reuse cached release history; after the freshness interval verify an ETag/304 response. Simulate 403/429 and confirm no further REST calls before cooldown, even after restart. Enable the watcher and verify the persisted daily cadence and pinned-source skip.
- Disable global backup retention and override an individual source to Always keep; then enable global retention and override another source to Do not keep. Stage updates and verify that both recovery packages remain until restart; after verified completion only opted-out previous-version references and unreferenced archives are removed. Check interrupted updates, current receipt preservation and unrelated archives. Verify all notification switches persist, progress remains in status, errors and confirmations remain visible, and only enabled toast categories appear.
