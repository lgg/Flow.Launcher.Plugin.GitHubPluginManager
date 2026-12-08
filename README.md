<div align="center">
  <img src="docs/assets/logo.svg" width="100" height="100" alt="GitHub Plugin Manager logo">
  <h1>GitHub Plugin Manager</h1>
  <p><strong>Your plugins. Your sources. Your updates.</strong></p>
  <p>A plugin and portable setup manager for <a href="https://github.com/Flow-Launcher/Flow.Launcher">Flow Launcher</a>.<br>Manage GitHub releases, native Store plugins, private forks and reusable configuration profiles.</p>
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

## Features

| Feature | What you can do |
| --- | --- |
| **GitHub plugins and forks** | Track public or private repositories, inspect releases, install and update compatible ZIP packages independently of the official store. |
| **Visual manager** | Browse installed plugins and sources, filter tracked and managed plugins, discover forks and inspect available updates in a dedicated window. |
| **Existing plugins** | Verify a plugin's ID and bind or adopt its GitHub source without reinstalling. See tracked and managed labels in the native Plugins list. |
| **Release controls** | Choose stable or prerelease channels, pin an exact release tag and filter assets by architecture or filename. |
| **Batch updates** | Review and apply eligible updates together, with optional update notifications. |
| **Portable profiles** | Export and restore a mixed Store/GitHub setup, including tracked sources and selected preferences, using JSON, ZIP or a public/private GitHub repository. |
| **Settings migration** | Automatically discover eligible JSON settings, include all available files or select individual files, preview their contents and restore them offline. |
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

Already installed? Run `ghpm self` or use **Check and update manager** in its settings. You can also use Flow Launcher's `pm update` with the downloaded ZIP.

## Getting started

Open the manager with:

```text
ghpm gui
```

The manager contains three workspaces: **Plugins** for inventory and release actions, **Profiles** for portable setups, and **Settings** for authentication, notifications and backups. It supports Flow Launcher's light and dark themes and opens on the active monitor.

To track a GitHub plugin, enter its repository URL or `owner/repo`:

```text
ghpm add owner/repo
ghpm source owner/repo
```

Tracking does not install code. Select the compatible release package, review its plugin identity and approve installation if you trust the source. Use `ghpm bind owner/repo` or `ghpm adopt owner/repo` to link an existing installation without reinstalling it.

Check for updates with `ghpm updates`, or prepare eligible batch updates with `ghpm update all`.

### Private repositories

Public repositories work without signing in. For private plugin releases or configuration profiles, open **Flow Launcher Settings → Plugins → GitHub Plugin Manager** and choose **Verify and save** after entering a [fine-grained GitHub personal access token](https://github.com/settings/personal-access-tokens/new).

Grant **Contents: Read** for the relevant repositories. Write access is not required. The token is stored locally using Windows DPAPI encryption and is never included in exported profiles.

## Portable profiles

Move your plugin setup to another device, or keep a reusable configuration profile in GitHub.

### Export

1. Run `ghpm export` to open **Profiles → Export**. The manager discovers settings from the installed plugins' actual settings directories.
2. Select a plugin to inspect every discovered file or excluded folder in the details panel, including the reason it is excluded. Choose **Include all available settings** or **Choose / inspect files** to select individual files.
3. Use **Review and save** to inspect exactly which plugins and settings files are included or omitted, then save JSON (plugins and preferences) or ZIP (including selected settings).

| Display | Meaning |
| --- | --- |
| Settings selected / available: 0 / 3 | Three eligible files found; none selected yet. |
| Settings selected / available: 2 / 3 | Two of three eligible files selected for export. |
| Excluded entries: 4 (1 folders) | Four excluded entries, including one folder whose contents were not scanned. |
| None | No settings files found. |
| Restricted / Source excluded | Files or the plugin source are excluded from migration. |
| Unavailable | The plugin or settings directory is unavailable. |

The export table shows selected files out of the eligible total and a separate excluded-entry count. An excluded folder counts as one entry; its contents are not scanned. Known adapters for Runner Reborn, Window Manager and Web Search are recognized automatically when the selected files match their supported formats. Other eligible files use generic JSON migration. Web Searches custom icons (PNG, JPEG, GIF, BMP) and Runner Reborn managed PNG icons can be included alongside settings. The manager exports its own notification and label preferences as a generated, strictly allowlisted configuration. Settings remain opt-in; restricted files are not included.

### Restore and compare

1. Install GitHub Plugin Manager on the destination device and authorize private repositories if needed.
2. Run `ghpm profile` and load a local JSON/ZIP file or a GitHub reference, such as `owner/repo@main:flow-profile.json`.
3. Review the proposed actions, apply selected changes and restart/resume when required.
4. Use **Restore settings offline** for selected file and enabled-state changes; exit Flow Launcher and reopen it when the helper finishes.

Saved profiles support explicit comparison and synchronization with the installed setup, including base profiles and device-specific overrides. There is no unattended synchronization, automatic removal or downgrade. Manual-source plugins must already be installed with the matching ID to restore selected settings.

To host a portable ZIP profile on GitHub, extract its files into a repository. The root file is `flow-profile.json`. GitHub profiles are read-only to the manager.

See the [profile guide](docs/profiles.md), [JSON schema](docs/profile.schema.json) and [example profile](docs/examples/flow-profile.json).

## Commands

| Command | Action |
| --- | --- |
| `ghpm` / `ghpm gui` | Open the command menu or visual manager |
| `ghpm installed` / `ghpm forks` | Browse installed plugins and detected forks |
| `ghpm untracked` / `ghpm import all` | Discover and import existing sources |
| `ghpm add owner/repo` | Track a repository |
| `ghpm list [search]` | Browse tracked sources |
| `ghpm source owner/repo` | Inspect releases and choose a package |
| `ghpm bind owner/repo` / `ghpm adopt owner/repo` | Link or accept an installed build |
| `ghpm updates` / `ghpm check` | Check releases or refresh cached results |
| `ghpm update all` | Prepare eligible batch updates |
| `ghpm version owner/repo TAG` | Pin a release tag; use `latest` to clear |
| `ghpm replace owner/repo` | Explicitly replace with an equal/older fork |
| `ghpm rollback owner/repo` | Restore the previous saved package |
| `ghpm export` / `ghpm profile` | Export or restore a portable setup |
| `ghpm profile check` / `ghpm profile resume` | Compare again or resume a profile |
| `ghpm watch on/off` | Toggle update notifications |
| `ghpm remove owner/repo` | Untrack a source without uninstalling |
| `ghpm self` | Update this manager |

For all commands, options and recovery steps, see the [usage guide](docs/usage.md#commands).

## Safety and limitations

- Packages are checked for matching plugin IDs, manifest versions, safe archive paths and available SHA-256 digests before installation. These checks do not prove that plugin code is trustworthy.
- The manager never automatically installs updates, removes plugins missing from profiles, or silently downgrades plugins.
- GitHub bindings do not override the native Store's update policy. Avoid Store updates that would replace a managed fork.
- Only eligible JSON settings and approved raster icons are portable. Credentials, history, caches, other binaries and manager internals are excluded; automated secret detection is not exhaustive. Review configuration files, device paths and imported commands before sharing or applying a profile.
- Some operations require a restart. Equal/older fork replacement and rollback require two restarts; offline settings restore requires Flow Launcher to be closed.

## Documentation

- [Usage and commands](docs/usage.md)
- [Portable profiles and settings migration](docs/profiles.md)
- [Fork replacement, backups and recovery](docs/usage.md#forks-and-recovery)
- [Security and limitations](docs/usage.md#security-and-limitations)
- [Build from source](docs/development.md)
- [Changelog](CHANGELOG.md) · [Releases](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases)

## License

This project is licensed under the [MIT License](LICENSE).

Third-party dependencies and plugins managed by this application retain their own licenses.

---

<div align="center">
  <sub>Built for Flow Launcher · No telemetry · No account required for public repos</sub>
</div>
