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
    <img src="https://img.shields.io/badge/Flow%20Launcher-2.1.0%2B-326dc5" alt="Flow Launcher 2.1.0 or later">
    <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4" alt="Windows 10 and 11">
  </p>
  <p>
    <a href="#features">Features</a> ·
    <a href="#installation">Installation</a> ·
    <a href="#getting-started">Getting started</a> ·
    <a href="#commands">Commands</a> ·
    <a href="#documentation">Documentation</a>
  </p>
</div>

---

## Features

| | |
| --- | --- |
| **Portable profiles** | Export and restore a mixed Store/GitHub setup from JSON, ZIP or a public/private GitHub repository. |
| **Settings migration** | Automatically discover eligible JSON settings, include all or choose files individually, preview them and restore offline with backups and rollback. |
| **Saved profiles** | Compare desired setup with installed state, use inherited device profiles and apply reviewed changes. |
| **Direct GitHub sources** | Track public and authorized private repositories by URL or `owner/repo`, independently of the official store. |
| **Updates in Flow Launcher** | Check release tags, choose compatible ZIPs and update tracked plugins individually or in a batch. |
| **Fork support** | Bind a source to the plugin's actual ID, including an explicit replacement with an equal-version fork. |
| **Release channels** | Stable by default, optional prereleases, exact release tag pins, architecture filtering and custom filename regexes. |
| **Backups and recovery** | Save the installed package before updates; restore the previous package or recover an interrupted replacement. |
| **Self-update** | The manager automatically tracks its own releases after installation; update it from its settings or with `ghpm self`. |
| **GitHub authentication** | Use an encrypted personal access token for private releases and authenticated API requests. |
| **Native settings and manager window** | Browse installed plugins, tracked sources, releases and settings in Flow Launcher's light and dark themes. |
| **Plugin discovery** | Detect forks through GitHub metadata, compare catalog sources and import installed plugins after checking release IDs. |
| **Managed labels** | See tracked and verified managed packages in the native Plugins list without editing plugin files. |
| **Optional notifications** | Check for updates periodically while Flow is running. Nothing is installed automatically. |
| **Package validation** | Verify release size and available SHA-256 digests, validate archive paths and plugin metadata before installation. |

## Installation

**Requirements:** Windows 10/11 and Flow Launcher **2.1.0 or newer**.

1. Download the [latest plugin ZIP](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip).
2. Open Flow Launcher and enter `pm install` followed by the ZIP's local path.
3. Select the install result and restart Flow Launcher when prompted.

Already installed? Use `pm update` with the new ZIP. From version 1.2.0 onward the manager registers its own source automatically: use `ghpm self` or the **Check and update manager** button in its settings.

You can also install with the direct release URL:

```text
pm install https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip
```

## GitHub authentication

Open **Flow Launcher Settings → Plugins → GitHub Plugin Manager**. Paste a [fine-grained personal access token](https://github.com/settings/personal-access-tokens/new) with **Contents: Read** for the repositories you want to manage, then choose **Verify and save**. The token is encrypted using Windows DPAPI for your current Windows account. Public repositories can still be managed without a token.

Private releases use the GitHub asset API, including signed download redirects without forwarding the token. Organization repositories may require token approval or SSO authorization. See [authentication details](docs/usage.md#github-authentication).

## Visual manager

Open `ghpm gui` for the dedicated manager workspace, or choose **Open manager window** in Flow Launcher **Settings → Plugins → GitHub Plugin Manager**. Search and filter installed plugins, inspect GitHub releases, import verified sources, update or restore packages. The Profiles view handles export, import, comparison and saved profile references. Authentication, notifications and backups are in the separate Settings view.

Use `ghpm list` for explicit installed/bound, bind-required and unknown states. `ghpm bind owner/repo` verifies a release ZIP against a loaded plugin ID and links it without installing or updating anything.

The native Plugins list can display `[Tracked by GitHub Plugin Manager]` or `[Managed by GitHub Plugin Manager]` on the description. This is a reversible in-memory annotation, not a change to the plugin's version or manifest. Existing sources can be adopted without reinstalling: use `ghpm adopt owner/repo` or Take under management in the window. An exact release match is verified; a different installed build is marked adopted and unverified. The Managed filter includes both. Reopen Flow Launcher settings or restart if an already-rendered card does not refresh.

## Portable setup profiles

Move a setup to a fresh Flow Launcher installation:

1. On the old device, run `ghpm export`. The manager discovers settings from each plugin's actual directory. Choose plugins, then **Include all available settings** or **Choose settings files**; review the selection and save JSON or portable ZIP.
2. On the new device, install this manager and authorize private repositories if needed.
3. Open `ghpm profile`, select the local file or enter a GitHub profile reference such as `owner/repo@main:flow-profile.json`, and compare.
4. Apply selected actions; restart and resume to finish preferences. Restore selected settings offline when instructed.

Profiles preserve native Store sources separately from GitHub bindings and never remove extra plugins automatically. A portable ZIP can be extracted into a private GitHub repository for reuse. Profiles are read-only on GitHub; export is local.

See [Portable profiles](docs/profiles.md), the [JSON schema](docs/profile.schema.json) and [example](docs/examples/flow-profile.json). Windows x64/Arm64 offline helpers are packaged with the release; settings restoration requires Flow Launcher to be closed. Review imported commands, local paths and possible sensitive values before using or sharing a profile.

## Getting started

**1. Add a source**

```text
ghpm add lgg/Flow.Launcher.Plugin.WindowManager
```

Select **Track**. This saves the repository without installing software.

**2. Choose a package**

```text
ghpm source lgg/Flow.Launcher.Plugin.WindowManager
```

Select the release ZIP, review its plugin identity and approve the package if you trust the source. Restart when prompted.

**3. Keep plugins updated**

```text
ghpm updates
ghpm update all
```

Review release results, select individual updates or prepare all eligible updates at once. A single restart applies the normal batch changes.

> [!NOTE]
> GitHub release tags are used to estimate available updates. The downloaded `plugin.json` determines the actual installed version. If a repository uses unrelated tags, select its package manually. GitHub Plugin Manager does not override Flow Launcher's native store updates.

## Commands

| Command | Action |
| --- | --- |
| `ghpm` | Open the command menu |
| `ghpm gui` | Open the visual manager |
| `ghpm profile` / `ghpm export` | Import/compare or export a portable setup |
| `ghpm profile check` / `ghpm profile resume` | Re-read the current source or resume a saved application |
| `ghpm version owner/repo TAG` | Pin a release tag (use latest to clear) |
| `ghpm bind owner/repo` / `ghpm adopt owner/repo` | Link or accept an installed build without reinstalling |
| `ghpm installed` / `ghpm forks` | Browse installed plugins / detected GitHub forks |
| `ghpm untracked` / `ghpm import all` | Find and import existing sources |
| `ghpm self` | Check and update this manager |
| `ghpm add owner/repo` | Track a repository |
| `ghpm list [search]` | Browse tracked sources |
| `ghpm source owner/repo` | View releases, select a ZIP and manage a source |
| `ghpm updates` / `ghpm check` | Check releases / bypass the release cache |
| `ghpm update all` | Prepare eligible updates in a batch |
| `ghpm replace owner/repo` | Explicitly replace with an equal/older fork |
| `ghpm rollback owner/repo` | Restore the previous saved package |
| `ghpm watch on/off` | Toggle update notifications |
| `ghpm remove owner/repo` | Untrack a source without uninstalling |

See the [complete command reference](docs/usage.md#commands) for installation, filtering, rollback and recovery commands.

## Documentation

- [Portable profiles and settings migration](docs/profiles.md)
- [Usage and commands](docs/usage.md)
- [Fork replacement, backups and recovery](docs/usage.md#forks-and-recovery)
- [Security and limitations](docs/usage.md#security-and-limitations)
- [Build from source](docs/development.md)
- [Changelog](CHANGELOG.md)

> [!IMPORTANT]
> Plugins run code with your account's permissions. Only approve repositories you trust. Archive validation and checksums protect package integrity; they do not prove that the plugin is safe.

---

<div align="center">
  <sub>Built for Flow Launcher · No telemetry · No account required for public repos</sub>
</div>
