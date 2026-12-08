# Usage guide

The default action keyword is `ghpm`. You can change it in Flow Launcher settings. Repository URLs must refer to public GitHub repositories, not individual files or release pages.

## Commands

| Command | Purpose |
| --- | --- |
| ghpm | Command menu |
| ghpm add owner/repo | Track a repository, without installing code |
| ghpm list [search] | List sources and installed versions |
| ghpm source owner/repo | Inspect latest matching release, choose ZIP, manage source |
| ghpm install owner/repo | Install, update or bind a source |
| ghpm update owner/repo | Choose a release ZIP |
| ghpm updates | Check all sources (five-minute release cache) |
| ghpm check | Refresh release checks without the cache |
| ghpm update all | Update tracked, bound, installed plugins with one unambiguous newer ZIP |
| ghpm prerelease owner/repo on/off | Opt in/out of beta and prerelease tags per source |
| ghpm asset owner/repo REGEX | Filter ZIP filenames using a case-insensitive regular expression |
| ghpm asset owner/repo clear | Clear the filter |
| ghpm replace owner/repo | Explicitly replace with an equal/older fork release |
| ghpm rollback owner/repo | Restore the last saved package, including a different build with the same version |
| ghpm resume owner/repo | Install the staged replacement/rollback after restarting |
| ghpm recover owner/repo | Restore the original backup if the current plugin was removed and the pending installation cannot finish |
| ghpm cancel owner/repo | Clear a pending operation if a plugin remains installed |
| ghpm remove owner/repo | Stop tracking, keep installed plugin and backups |
| ghpm releases owner/repo | Open release notes in the browser |
| ghpm watch on/off | Enable or disable optional update notifications (approximately every six hours while Flow runs) |
| ghpm backups | Open the local archive directory |
| ghpm restart | Save settings and restart Flow Launcher |

Example asset filter: **^Window[ ._-]Manager-.*\.zip$**. With multiple matching ZIPs, manual selection is available; batch updates skip ambiguous assets instead of guessing. Draft releases, incompatible explicit OS/architecture markers, oversized ZIPs and prerelease tags (unless opted in) are excluded. The scan covers up to 90 recent releases and returns the newest published release matching the filter.

## Forks and recovery

A source is pinned to the ID read from its selected package. If the ID is already bound to another source, untrack the old source first. A newer fork build can replace the installed plugin through the normal update API. If the installed version is equal or newer, selecting an unbound source merely binds it without replacing the installed build. To actually install that equal/older fork, explicitly use **ghpm replace owner/repo**.

Flow Launcher rejects installing an equal/older numeric version over an installed one. This manager uses its supported uninstall/install APIs rather than modifying loaded DLLs. Replacement/rollback therefore requires two restarts:

1. Select the explicit replace or rollback action. The manager validates the package and saves the previous binary ZIP and a persistent journal before requesting removal of the old version (plugin data files are not deleted).
2. Restart Flow Launcher, then run **ghpm resume owner/repo**. The saved package is revalidated and installed.
3. Restart to load it.

If interrupted, the journal and ZIP remain available. Run ghpm resume again: the manager checks the actual installed payload, retries removal only when it matches the verified original backup, or finishes recovery if the desired package is already installed. If the plugin has already been removed and the pending package cannot be installed, run ghpm recover owner/repo to restore the original backup instead. Untracking is blocked during a pending operation. The manager itself supports forward updates, but cannot uninstall itself for rollback/replacement; its backup ZIP is available for manual recovery.

A normal update uses the host's supported update API and leaves the plugin's separate settings directory intact. The explicit uninstall/install flow used for replacement and rollback preserves the separate plugin data files, but Flow may reset host-level action keywords or enabled/disabled state; check these after reinstall. The binary backup is not a snapshot of settings; a plugin that changes its settings schema may require manual migration on downgrade. Backups and pending archives are kept locally in the manager's settings directory; old archives are retained intentionally and may be manually removed when no operation references them.

**Important:** the manager's source binding applies to its own actions, not the native store's update policy. Flow Launcher can still offer updates from the official store for the same ID. Do not use the store to update a fork managed here; disable native automatic plugin updates if they would replace your fork. This plugin does not change host-wide update settings.

## Security and limitations

- Only explicit actions install or modify plugins. Automatic notifications are off by default; enabling them never installs code.
- Public GitHub repositories only. No account token is required or stored. GitHub's unauthenticated API rate limit applies; HTTP failures are surfaced separately from no releases.
- Downloads are restricted to the selected repository's GitHub Release URLs and GitHub's release asset hosts. Size and published SHA-256 digest are verified when a digest is provided. A digest is not a signature or proof that the publisher is trustworthy.
- ZIPs are validated and normalized before passing them to Flow: one manifest, safe paths, no traversal/links/device names/duplicate entries, bounded expanded bytes, expected plugin executable and icon, numeric manifest version and stable ID. A single wrapper folder is accepted.
- The manager never edits loaded plugin DLLs, never manages built-in plugins, refuses target-folder collisions and redirected user plugin directories, and refuses duplicate bindings.
- Plugin code is trusted only by the user. Inspect the repository, release and manifest before approving it. Backups protect binary files; they are not a full system snapshot.
- Flow's native installer controls minimum host version prompts, final filesystem installation and settings. If it refuses installation, the manager reports the error and retains backups.

