# Portable profiles

A profile is desired plugin configuration, not a backup of Flow Launcher's executable or its entire user data directory. Export a setup, edit it if needed, and restore it from a local JSON or ZIP, or a public/private GitHub repository.

## Quick start

1. On the source machine, open `ghpm export`. Settings discovery runs when Export is opened; **Read current setup** rescans. Select plugins and use **Include all available settings** or **Choose / inspect files…** for a per-file selection.
2. Save JSON (plugins and preferences only) or a portable ZIP (selected settings included). To host a ZIP profile on GitHub, extract its contents into a repository folder; keep `flow-profile.json` and its relative settings paths together. For example, `owner/repo@main:laptop-win/flow-profile.json` loads a device-specific profile. The manager only reads GitHub profiles; upload files using Git or another GitHub client. Do not upload backups, credentials or other application data.
3. On the destination machine, install GitHub Plugin Manager. Configure a PAT if private repositories are required.
4. Open **Profiles → Import / compare** with `ghpm profile`. Browse a local file or paste a GitHub reference, then **Load and compare**. Inspect the action and source for each plugin. Select only desired changes.
5. Apply selected actions. Restart Flow Launcher when packages have been staged, then **Resume last profile** or compare the saved profile again. Completed installations are not repeated. Conflicts, unsupported plugins and failures remain visible.
6. Apply keyword changes on loaded plugins. For selected settings and enable/disable changes, use **Inspect settings** and **Restore settings offline**. Exit Flow Launcher (not Restart), leave it closed until the helper reports completion, then reopen. Compare again.

## Profile sources

| Reference | Meaning |
| --- | --- |
| Local absolute path | JSON file or ZIP containing flow-profile.json |
| owner/repo | Default branch, flow-profile.json |
| owner/repo@feature/setup:profiles/desktop.json | Explicit ref and path; preferred for slash-containing branch names |
| https://github.com/owner/repo/blob/main/flow-profile.json | GitHub file URL |

GitHub profiles resolve a commit and read regular files through its pinned Git tree and blobs (Contents: Read permission). Links/submodules, truncated trees, invalid hashes and oversized inputs are rejected. No writes to GitHub. Private profile and plugin repositories must be authorized separately by the PAT.

## Format

See the [JSON schema](profile.schema.json) and [example](examples/flow-profile.json). Runtime checks are stricter than JSON Schema (cross-entry ID/repository uniqueness, safe paths, file hashes, release regex and adapter constraints).

- `schemaVersion: 1`, `name`, `plugins` are required. Each entry has a stable `key`, display `name`, source and actual plugin ID. GitHub track-only entries may omit ID and use `install: false`.
- `store`: install/update from the native catalog by exact ID. Explicit numeric Store versions must be available in the catalog or already installed. No replacement of a bound GitHub fork.
- `github`: normalized repository, `version: "latest"` or exact release tag, optional prerelease/assetPattern, and management intent (track, bind, managed). Tag pins persist in the manager; change via `ghpm version owner/repo latest` or source settings. Actual package ID and version are validated. Numeric tags must agree with the manifest for explicit pins.
- `builtin`: preferences only, never install. `manual`: unconfirmed source; never install or update binaries. Selected settings can be restored only for an already installed, supported plugin with the matching ID.
- `enabled`, `actionKeywords`: optional; missing means leave unchanged. Shared keyword conflicts are surfaced rather than silently reassigned. Plugins owning their own keyword panel use plugin settings instead.
- `settings`: an array of objects with relative `path` (bundle member), relative `target` (within the plugin settings directory), and SHA-256 `sha256`. `settingsMode` is none, settings or custom. `settingsVersion` records the originating plugin version; major mismatches are blocked.

## Device overrides

Use an `extends` array of relative profile paths. Parents are loaded in listed order, then the current file. A later entry with the same exact plugin identity replaces the complete earlier entry; it does not merge individual settings properties. For an unbound track-only source, the key is its identity. The result is checked for duplicate IDs, repositories and keys. Cycles, excessive depth and traversal are rejected. Paths are relative to the file declaring them; keep common profiles in the same folder as device profiles or below it. For example:

```json
{
  "schemaVersion": 1,
  "name": "Laptop",
  "extends": ["base.json"],
  "plugins": []
}
```

Add complete device-specific entries to override local paths or monitor layouts. The manager does not invent drive letters or monitor IDs.

## Settings migration

Settings are discovered automatically from the actual host metadata settings directory, resolved by plugin ID (not the display name). **Settings selected / available** shows the number selected out of the eligible total (for example, 0 / 3). **Excluded entries** is a separate count of files and unscanned folders. **None** means no settings files were found in an accessible or not-yet-created directory. **Restricted** or **Source excluded** means files or the source are excluded; **Unavailable** indicates the host did not expose a usable directory or the plugin is absent. Partial scans have an explicit diagnostic.

Select a plugin to see its settings directory and an inline file table with names, sizes, export status and the individual exclusion reason. Excluded directories count as a single entry; their children are not scanned. Open the directory in Explorer, choose individual files with checkboxes, or preview the included files. **Review and save** shows the included and omitted plugins and the included, unselected and excluded settings entries before choosing an output file. This is a portable configuration profile, not a full directory backup. **Include all available settings** applies to included plugins only and skips restricted entries. Nothing is selected automatically. Refresh preserves only unchanged selections; a changed file must be rescanned before export. The scanner is bounded to 512 entries and 32 MiB of reads per plugin, and supports JSON files and approved raster icon files up to 2 MiB, nested at most two directories deep. Profiles allow up to 30 selected files per plugin and a 24 MiB overall bundle limit including profile metadata.

The manager's own raw state, tokens, backups, logs, caches, histories, other binary files and obvious credential or private history fields are excluded; automated secret detection is not exhaustive. Inspect files before uploading to a private or public repository. Unconfirmed/manual plugin sources can export selected settings, but they must already be installed with the same exact ID on the destination device; profiles never install or update these sources.

### Portable icons and manager preferences

- **Web Searches:** include original raster images in `CustomIcons/` (PNG, JPEG, GIF, uncompressed BMP). References retain their original names.
- **Runner Reborn:** include PNG files in `Icons/`, the plugin's managed icon storage. External absolute paths are not copied.
- Icons are restricted to the exact known plugin IDs and settings directories, with bounded dimensions, file sizes and raster validation. Unsupported variants (such as animated PNG and compressed BMP) are excluded. Export and import inspection warn when a selected configuration references an icon not included in the bundle. Review missing icons manually; the manager does not invent or download replacements.
- **GitHub Plugin Manager:** `ManagerPreferences.json` is generated from two booleans, update notifications and native labels. It contains no token, source database, archive, journal or saved-profile history. Apply the dedicated reviewed manager-settings action while Flow is running; the original local source records and self-update policy remain unchanged.

Custom mode is selected automatically when every selected file matches a known adapter: Runner Reborn (commands), Window Manager (recognized percentage settings), or built-in Web Searches (HTTP(S) search templates with safe custom-icon filenames), including supported icon assets. Generated manager preferences have their own strict validation. Other eligible JSON schemas or mixed file selections use generic settings mode after review. Commands are never executed by the manager; review paths, arguments, administrator flags and monitor preferences before using the restored plugins. A generic JSON file may have additional plugin-specific behavior.

The Windows x64/Arm64 offline helper is shipped with the plugin. It checks that Flow Launcher is closed, backs up originals, checks hashes and current state, stages atomic file replacements and patches only selected Disabled values in the known host settings structure. It refuses incompatible host schema, links, manager-owned paths and changes after preview. Keep Flow closed until completion. If interrupted, **Resume offline restore** rechecks the staged transaction. **Rollback offline restore** restores original files only when no newer changes would be overwritten. Backups and journals stay local. The helper is not a background sync service and does not run imported commands.

## Saved profiles and drift

Save a named location in **Saved profiles**, then compare it explicitly. The workspace records the last compared revision and a successfully satisfied applied revision. GitHub revisions are commit SHAs; local revisions are content hashes. Re-reading the source fetches a new revision. Comparing a loaded bundle keeps that exact snapshot. Profiles absent from the current configuration never trigger uninstallation. Equal/older fork replacement remains an explicit operation outside profile apply.

## Limits

Profiles do not synchronize Flow's entire configuration, themes, history, credentials, executable files or arbitrary plugin databases. Native catalog availability and plugin package compatibility depend on Flow Launcher and the source. Store versions not in the current catalog are not downloaded from guessed URLs. Unknown/external plugin identities require manual review. A known GitHub binding controls this manager, not Flow's independent native update policy. No automatic bidirectional or unattended sync.

### Restore safeguards

The offline helper reserves the same per-user startup mutex as Flow Launcher 2.1 and later before applying or rolling back settings; it also checks for running Flow processes throughout the transaction. Before replacing a file it rechecks the expected original hash, then verifies the written bytes and checks all targets before marking the journal complete. External changes are not silently overwritten during recovery. The mutex prevents normal same-session application initialization during guarded writes, but Flow reads its initial settings before acquiring it. It is not a lock against unrelated programs or other accounts. Do not start Flow until the helper reports completion.

Portable raster icons are checked against bounded format-specific preflight rules and decoded to pixels (all GIF frames) with StbImageSharp. Original approved image bytes are retained. The validation is not a guarantee of decoder behavior in every external application.

### Native package recovery

Native Store operations initiated through a profile save the approved package and, for updates, the original package backup in a per-plugin recovery journal before calling the native installer. No GitHub binding is created. Clean rejections clear the journal; uncertain or partial outcomes keep it. A profile compare offers an explicit **Resume Store operation** action, or use `ghpm native-resume`, `ghpm native-cancel`, and `ghpm native-recover` to list pending operations and select an ID. Recovery checks the saved hashes, exact plugin identity, loaded version and both directories; it never automatically deletes conflicting folders. These journals cover operations initiated by this manager, not updates performed independently by Flow Launcher.

Every successful native Store install or update retains its recovery journal until post-restart verification and cleanup. An unreadable or empty journal is preserved and blocks operations for that ID, but does not prevent verification of other journals. Profile previews snapshot catalog metadata; changes to the reviewed URL or source require a new comparison. A pending native operation can be resumed from a profile only when the profile permits installation and the saved version matches its version policy; otherwise resolve it separately. The offline helper persists `rolling back` before reverting files; interrupted rollback must be resumed as rollback rather than applied in the opposite direction.

Choosing `ghpm native-recover` persists original-recovery intent before the host installs the saved backup. `native-resume` subsequently continues in that direction, and a profile cannot treat it as a pending forward update. The original package is verified after restart before the journal is cleared. Unknown nonempty or linked plugin directories block recovery until their identity can be established.

New native package backups may omit bounded UTF-8 diagnostic logs directly under `logs/`, but always preserve manifest-declared executable and icon paths and all other payload files. The backup policy is persisted and reused by cancel and resume. Native recovery listings report damaged journals independently of valid entries.
