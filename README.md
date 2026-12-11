<div align="center">
  <img src="docs/assets/logo.svg" width="100" height="100" alt="GitHub Plugin Manager logo">
  <h1>GitHub Plugin Manager</h1>
  <p><strong>Your plugins. Your sources. Your updates.</strong></p>
  <p>A plugin and portable setup manager for <a href="https://github.com/Flow-Launcher/Flow.Launcher">Flow Launcher</a>.<br>Install and update GitHub plugins and forks. Back up, restore and compare plugin setups across Windows devices.</p>
  <p>
    <a href="https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip"><img src="https://img.shields.io/badge/DOWNLOAD-326dc5?style=for-the-badge&logo=github&logoColor=white" alt="Download latest release"></a>
  </p>
  <p>
    <a href="https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest"><img src="https://img.shields.io/github/v/release/lgg/Flow.Launcher.Plugin.GitHubPluginManager?color=326dc5" alt="Latest release"></a>
    <a href="https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/actions/workflows/build.yml"><img src="https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/actions/workflows/build.yml/badge.svg" alt="Build and tests"></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-326dc5" alt="MIT License"></a>
    <img src="https://img.shields.io/badge/Flow%20Launcher-2.1.0%2B-326dc5" alt="Flow Launcher 2.1.0 or later">
    <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4" alt="Windows 10 and 11">
  </p>
  <p>
    <a href="#features">Features</a> ·
    <a href="#installation">Installation</a> ·
    <a href="#getting-started">Getting started</a> ·
    <a href="#portable-profiles">Portable profiles</a> ·
    <a href="#commands">Commands</a> ·
    <a href="#documentation">Documentation</a>
  </p>
</div>

---

<div align="center">
  <p><strong>Quick installation</strong></p>
  <p>Open Flow Launcher, paste the command below and select the install result.</p>
</div>

```text
pm install https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip
```

<p align="center">Already installed? Update with <code>ghpm self</code>.</p>

---

## Features

| Feature | What you can do |
| --- | --- |
| **GitHub plugins and forks** | Track public or private repositories, inspect releases, install and update compatible ZIP packages independently of the official store. |
| **Visual manager** | Browse installed plugins and sources, filter tracked and managed plugins, discover forks and inspect available updates in a dedicated window. |
| **Existing plugins** | Verify a plugin's ID and bind or adopt its GitHub source without reinstalling. See tracked and managed labels in the native Plugins list. |
| **Release controls** | Choose stable or prerelease channels, pin an exact release tag and filter ZIP filenames and exclude incompatible architecture markers. |
| **Batch updates** | Review and apply eligible updates together, with optional update notifications. |
| **Portable profiles** | Export and restore a mixed Store/GitHub setup, including tracked sources and selected preferences, using JSON, ZIP or a public/private GitHub repository. |
| **Settings migration** | Discover eligible settings and supported custom icons, choose files, review exclusions and restore settings with local backup and rollback. |
| **Saved profiles** | Save profile references, compare with the current installation, inherit base profiles for different devices and apply selected changes. |
| **Backups and recovery** | Back up installed packages before updates, explicitly replace equal/older fork versions, roll back and resume interrupted operations. |
| **Private repositories** | Authenticate with a personal access token encrypted for your Windows account. |
| **Self-update** | Update the manager directly from Flow Launcher using `ghpm self`. |

## Installation

**Requirements:** Windows 10/11 and Flow Launcher **2.1.0 or newer**. The offline settings restoration helper supports Windows x64 and Arm64.

1. Download the [latest plugin ZIP](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip).
2. Open Flow Launcher and enter `pm install` followed by the ZIP's local path.
3. Select the install result and restart Flow Launcher when prompted.

Alternatively, install directly from the release URL:

```text
pm install https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip
```

Already installed? Run `ghpm self` or use **Check and update manager** in its settings. Restart Flow Launcher when prompted.

## Getting started

Open the manager with:

```text
ghpm gui
```

The Plugins workspace opens with one lightweight local inventory read. Use **Scan GitHub sources** to discover repository and fork metadata when needed. Browsing and filtering use the last known verification status without hashing package files; overlapping launcher queries share one local scan. Release-policy commands read saved source settings without scanning plugin payloads. Release reviews run asynchronously and update the open launcher when complete.

The manager contains three workspaces: **Plugins** for inventory and release actions, **Profiles** for portable setups, and **Settings** for authentication, notifications and backups. It follows Flow Launcher's light and dark themes. A newly created window opens on the monitor containing the cursor.

To track a GitHub plugin, enter its repository URL or `owner/repo`:

```text
ghpm add owner/repo
ghpm source owner/repo
```

Tracking does not install code. Select the compatible release package, review its plugin identity and approve installation if you trust the source. Use `ghpm bind owner/repo` to link an existing installation for tracking, or `ghpm adopt owner/repo` to accept the installed build for future managed updates. Neither reinstalls the plugin; adoption does not prove the installed build's origin.

To install or update directly, enter `ghpm install owner/repo` or `ghpm update owner/repo` and select **Check GitHub releases** (or **Track and check** for a new repository). The open launcher automatically replaces the checking status with the results when the check finishes. Choose the release ZIP directly. If you have switched to another query, the **Review results** notification lets you return to the completed check. Checks and downloads report their status; use `ghpm status` to see download progress, inactivity and elapsed time, validation, backup or installation details. Use `ghpm api` to inspect observed API usage and quota without network calls. Settings let you configure backup retention and notification categories; source settings override backup retention per repository. Configure GitHub package timeouts under Settings → Download timeouts (5 minutes without data, 10 minutes total by default). Tracking alone never installs a plugin.

Check for updates with `ghpm updates`, or prepare eligible batch updates with `ghpm update all`.

### Private repositories

Public repositories work without signing in. For private plugin releases or configuration profiles, open **Flow Launcher Settings → Plugins → GitHub Plugin Manager** and choose **Verify and save** after entering a [fine-grained GitHub personal access token](https://github.com/settings/personal-access-tokens/new).

Grant **Contents: Read** for the relevant repositories. Write access is not required. The token is stored locally using Windows DPAPI encryption and is never included in exported profiles.

## Portable profiles

Move your plugin setup to another device, or keep a reusable configuration profile in GitHub.

### Export a setup

1. Run `ghpm export`.
2. Select plugins and use **Include all available settings** or **Choose / inspect files…**. The details panel shows each file or excluded folder, its status and exclusion reason.
3. Choose **Review and save…** to review what will be exported. Save **JSON** for plugin configuration and supported host preferences, or **ZIP** to also include selected settings files.

Settings files are opt-in. Backup copies, caches, histories, credentials and other restricted files are excluded.

### Restore from GitHub or a local file

Install the manager on the destination device and configure private repository access if necessary. Run `ghpm profile` to open **Profiles → Import / compare**.

Paste a local JSON/ZIP path or a GitHub reference into **Profile location**. For a profile stored in a device-specific folder:

```text
owner/my-flow-config@main:laptop-win/flow-profile.json
```

| GitHub input | Meaning |
| --- | --- |
| `owner/repo` | `flow-profile.json` on the default branch |
| `owner/repo@ref:path/to/flow-profile.json` | Explicit branch, tag or commit and profile path |
| `https://github.com/owner/repo/blob/main/flow-profile.json` | GitHub file URL |

1. Select **Load and compare**, inspect the proposed actions and select trusted changes.
2. Select **Apply selected** to install or update eligible plugins, apply supported live preferences or update source bindings. Restart when required and use **Resume last profile** or load and compare again.
3. For installed plugins with pending settings-file or enabled-state changes, select the relevant preference rows, inspect settings and choose **Restore settings offline…**. Exit Flow Launcher completely and reopen after the helper reports completion.
4. Compare again to verify remaining differences. Manual-source plugins must already be installed with the matching ID.

Use **Saved profiles** to save named references and compare a configuration again. Base profiles and device-specific overrides are supported. Comparison and application are explicit, not unattended synchronization.

### Store profiles in GitHub

Extract the exported ZIP into a folder in your configuration repository, keeping the manifest and relative settings paths together:

```text
my-flow-config/
  laptop-win/
    flow-profile.json
    settings/
  desktop-win/
    flow-profile.json
    settings/
```

Commit these files with Git or your preferred GitHub client. The manager reads GitHub profiles but does not publish or update them in the repository. Review files for sensitive values before uploading, even to a private repository.

### What can be migrated?

| Configuration | Support |
| --- | --- |
| Plugin sources, release pins and supported host preferences | GitHub and Store plugins, built-in preferences, tracked sources and manual-source records |
| Plugin settings | Eligible JSON files; specialized validation for Runner Reborn, Window Manager and Web Searches |
| Web Searches icons | Supported PNG, JPEG, GIF and uncompressed BMP files in `CustomIcons/` |
| Runner Reborn icons | Managed PNG files in `Icons/`; external image paths are not copied |
| Manager preferences | Update notifications and native plugin labels only; no tokens or internal records |

Missing referenced icons are reported in export review and import settings inspection. Generic JSON migration preserves selected files rather than translating arbitrary plugin schemas. Global Flow Launcher settings, themes, history and arbitrary databases are not part of this portable profile.

See the [profile guide](docs/profiles.md) for supported formats, size limits, device inheritance, compatibility checks and offline recovery.

## Commands

| Command | Action |
| --- | --- |
| `ghpm` / `ghpm gui` | Open the command menu or visual manager |
| `ghpm installed` / `ghpm forks` | Browse installed plugins and detected forks |
| `ghpm untracked` / `ghpm import all` | Discover and import existing sources |
| `ghpm add owner/repo` | Track a repository |
| `ghpm list [search]` | Browse tracked sources |
| `ghpm source owner/repo` | Inspect releases and choose a package |
| `ghpm install owner/repo` / `ghpm update owner/repo` | Track if needed, check releases and choose a ZIP |
| `ghpm bind owner/repo` / `ghpm adopt owner/repo` | Link or accept an installed build |
| `ghpm updates` / `ghpm check` | Use cached releases or conditionally revalidate |
| `ghpm update all` | Prepare eligible batch updates |
| `ghpm version owner/repo TAG` | Pin a release tag; use `latest` to clear |
| `ghpm replace owner/repo` | Explicitly replace with an equal/older fork |
| `ghpm rollback owner/repo` | Restore the previous saved package |
| `ghpm export` / `ghpm profile` | Export or restore a portable setup |
| `ghpm profile check` / `ghpm profile resume` | Reload a current profile or resume the last profile application |
| `ghpm profile saved` | Open saved profile references |
| `ghpm watch on/off` | Toggle update notifications |
| `ghpm remove owner/repo` | Untrack a source without uninstalling |
| `ghpm self` | Update this manager |

For all commands, options and recovery steps, see the [usage guide](docs/usage.md#commands).

## Safety and limitations

- Packages are checked for matching plugin IDs, manifest versions, safe archive paths and available SHA-256 digests before installation. Verification of installed release files rejects unexpected payloads; only bounded, non-binary UTF-8 diagnostic logs directly under `logs/` may be excluded. These checks do not prove that plugin code is trustworthy.
- GitHub and native Store installations and updates initiated by the manager are journaled before calling Flow. Clean failures restore the prior state; partial failures retain validated archives for guarded recovery. The manager checks staged files and retains all installation, update, replacement and rollback journals until the desired package is loaded and any conflicting original directory is gone after restart. Choosing original recovery persists that direction before installing the backup. New package backups omit narrowly identified runtime diagnostic logs, not known release members or manifest-declared executable/icon files.
- Inventory browsing displays the last known verification status. Background label checks and explicit source reviews recheck packages against the saved ZIP and can reuse recent display evidence (up to 30 seconds, with a working filesystem watcher and unchanged file stamps). Post-restart reconciliation, installation and update operations verify archive hashes and required payload bytes off the interface thread; canonical recovery archives are not recompressed. Flow's existing native description bindings may still need reopening.
- The manager never automatically installs updates, removes plugins missing from profiles, or silently downgrades plugins.
- GitHub bindings do not override the native Store's update policy. Avoid Store updates that would replace a managed fork.
- Only eligible JSON settings and approved raster icons are portable. Credentials, history, caches, other binaries and manager internals are excluded; automated secret detection is not exhaustive. Review configuration files, device paths and imported commands before sharing or applying a profile.
- Some operations require a restart. Equal/older fork replacement and rollback require two restarts; the running manager cannot downgrade or replace itself this way. Offline settings restore requires Flow Launcher to be closed; the helper reserves Flow's per-user startup mutex and checks for external changes before and after each write. Flow reads its initial settings before acquiring that mutex, so do not start it during restore.

## Documentation

- [Usage and commands](docs/usage.md)
- [Portable profiles and settings migration](docs/profiles.md)
- [Example profile](docs/examples/flow-profile.json) · [JSON schema](docs/profile.schema.json)
- [Fork replacement, backups and recovery](docs/usage.md#forks-and-recovery)
- [Security and limitations](docs/usage.md#security-and-limitations)
- [Build from source](docs/development.md)
- [Changelog](CHANGELOG.md) · [Releases](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases)

## License

This project is licensed under the [MIT License](LICENSE).

Third-party dependencies and plugins managed by this application retain their own licenses.

---

<div align="center">
  <sub>Built for Flow Launcher · No GitHub account required for public repositories</sub>
</div>
