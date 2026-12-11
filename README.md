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
    <a href="https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/lgg/Flow.Launcher.Plugin.GitHubPluginManager/build.yml?branch=master&amp;label=CI&amp;logo=github&amp;logoColor=white" alt="CI status"></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-326dc5" alt="MIT License"></a>
    <img src="https://img.shields.io/badge/Flow%20Launcher-2.1.0%2B-326dc5" alt="Flow Launcher 2.1.0 or later">
    <img src="https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4" alt="Windows 10 and 11">
  </p>
  <p>
    <a href="#features">Features</a> ·
    <a href="#commands">Commands</a> ·
    <a href="#installation">Installation</a> ·
    <a href="#getting-started">Getting started</a> ·
    <a href="#portable-profiles">Portable profiles</a> ·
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

<h2 align="center">Features</h2>

<table width="100%">
  <thead>
    <tr>
      <th width="300">Feature</th>
      <th width="740">What you can do</th>
    </tr>
  </thead>
  <tbody>
    <tr>
      <td><strong>GitHub plugins and forks</strong></td>
      <td>Track public or private repositories, inspect releases, install and update compatible ZIP packages independently of the official store.</td>
    </tr>
    <tr>
      <td><strong>Visual manager</strong></td>
      <td>Browse installed plugins and sources, filter tracked and managed plugins, discover forks and inspect available updates in a dedicated window.</td>
    </tr>
    <tr>
      <td><strong>Existing plugins</strong></td>
      <td>Verify a plugin's ID and bind or adopt its GitHub source without reinstalling. See tracked and managed labels in the native Plugins list.</td>
    </tr>
    <tr>
      <td><strong>Release controls</strong></td>
      <td>Choose stable or prerelease channels, pin an exact release tag and filter ZIP filenames and exclude incompatible architecture markers.</td>
    </tr>
    <tr>
      <td><strong>Batch updates</strong></td>
      <td>Review and apply eligible updates together, with optional update notifications.</td>
    </tr>
    <tr>
      <td><strong>Portable profiles</strong></td>
      <td>Export and restore a mixed Store/GitHub setup, including tracked sources and selected preferences, using JSON, ZIP or a public/private GitHub repository.</td>
    </tr>
    <tr>
      <td><strong>Settings migration</strong></td>
      <td>Discover eligible settings and supported custom icons, choose files, review exclusions and restore settings with local backup and rollback.</td>
    </tr>
    <tr>
      <td><strong>Saved profiles</strong></td>
      <td>Save profile references, compare with the current installation, inherit base profiles for different devices and apply selected changes.</td>
    </tr>
    <tr>
      <td><strong>Backups and recovery</strong></td>
      <td>Back up installed packages before updates, explicitly replace equal/older fork versions, roll back and resume interrupted operations.</td>
    </tr>
    <tr>
      <td><strong>Private repositories</strong></td>
      <td>Authenticate with a personal access token encrypted for your Windows account.</td>
    </tr>
    <tr>
      <td><strong>Self-update</strong></td>
      <td>Update the manager directly from Flow Launcher using <code>ghpm self</code>.</td>
    </tr>
  </tbody>
</table>

---

<h2 align="center">Commands</h2>

<table width="100%">
  <thead>
    <tr>
      <th width="480">Command</th>
      <th width="560">Action</th>
    </tr>
  </thead>
  <tbody>
    <tr>
      <td><code>ghpm</code> / <code>ghpm gui</code></td>
      <td>Open the command menu or visual manager</td>
    </tr>
    <tr>
      <td><code>ghpm installed</code> / <code>ghpm forks</code></td>
      <td>Browse installed plugins and detected forks</td>
    </tr>
    <tr>
      <td><code>ghpm untracked</code> / <code>ghpm import all</code></td>
      <td>Discover and import existing sources</td>
    </tr>
    <tr>
      <td><code>ghpm add owner/repo</code></td>
      <td>Track a repository</td>
    </tr>
    <tr>
      <td><code>ghpm list [search]</code></td>
      <td>Browse tracked sources</td>
    </tr>
    <tr>
      <td><code>ghpm source owner/repo</code></td>
      <td>Inspect releases and choose a package</td>
    </tr>
    <tr>
      <td><code>ghpm install owner/repo</code> / <code>ghpm update owner/repo</code></td>
      <td>Track if needed, check releases and choose a ZIP</td>
    </tr>
    <tr>
      <td><code>ghpm bind owner/repo</code> / <code>ghpm adopt owner/repo</code></td>
      <td>Link or accept an installed build</td>
    </tr>
    <tr>
      <td><code>ghpm updates</code> / <code>ghpm check</code></td>
      <td>Use cached releases or conditionally revalidate</td>
    </tr>
    <tr>
      <td><code>ghpm update all</code></td>
      <td>Prepare eligible batch updates</td>
    </tr>
    <tr>
      <td><code>ghpm version owner/repo TAG</code></td>
      <td>Pin a release tag; use <code>latest</code> to clear</td>
    </tr>
    <tr>
      <td><code>ghpm replace owner/repo</code></td>
      <td>Explicitly replace with an equal/older fork</td>
    </tr>
    <tr>
      <td><code>ghpm rollback owner/repo</code></td>
      <td>Restore the previous saved package</td>
    </tr>
    <tr>
      <td><code>ghpm export</code> / <code>ghpm profile</code></td>
      <td>Export or restore a portable setup</td>
    </tr>
    <tr>
      <td><code>ghpm profile check</code> / <code>ghpm profile resume</code></td>
      <td>Reload a current profile or resume the last profile application</td>
    </tr>
    <tr>
      <td><code>ghpm profile saved</code></td>
      <td>Open saved profile references</td>
    </tr>
    <tr>
      <td><code>ghpm watch on/off</code></td>
      <td>Toggle update notifications</td>
    </tr>
    <tr>
      <td><code>ghpm remove owner/repo</code></td>
      <td>Untrack a source without uninstalling</td>
    </tr>
    <tr>
      <td><code>ghpm self</code></td>
      <td>Update this manager</td>
    </tr>
  </tbody>
</table>

For all commands, options and recovery steps, see the [usage guide](docs/usage.md#commands).

---

<h2 align="center">Installation</h2>

**Requirements:** Windows 10/11 and Flow Launcher **2.1.0 or newer**. The offline settings restoration helper supports Windows x64 and Arm64.

1. Download the [latest plugin ZIP](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip).
2. Open Flow Launcher and enter `pm install` followed by the ZIP's local path.
3. Select the install result and restart Flow Launcher when prompted.

Alternatively, install directly from the release URL:

```text
pm install https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases/latest/download/Flow.Launcher.Plugin.GitHubPluginManager.zip
```

Already installed? Run `ghpm self` or use **Check and update manager** in its settings. Restart Flow Launcher when prompted.

---

<h2 align="center">Getting started</h2>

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

---

<h2 align="center">Portable profiles</h2>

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

---

<h2 align="center">Safety and limitations</h2>

- Packages are checked for matching plugin IDs, manifest versions, safe archive paths and published SHA-256 digests when available. These checks do not establish trust in plugin code; install only from sources you trust.
- Installations and updates use recovery journals and package backups to handle failures. Backups are not full system snapshots.
- Inventory shows the last known verification status; package operations recheck hashes and payloads.
- Updates, downgrades and plugin removals require explicit approval. Profiles never automatically remove missing plugins.
- Native Store updates may replace managed forks; avoid conflicting Store updates.
- Only eligible settings and approved icons are portable. Credentials, history, caches and binaries are excluded, but secret detection is not exhaustive. Review files and imported commands before sharing or applying profiles.
- Some operations require a restart. Equal/older fork replacement and rollback require two restarts; the running manager cannot replace or downgrade itself this way. Keep Flow Launcher closed until offline settings restoration completes.

See [security and limitations](docs/usage.md#security-and-limitations), [recovery](docs/usage.md#forks-and-recovery) and [portable profiles](docs/profiles.md) for details.

---

<h2 align="center">Documentation</h2>

- [Usage and commands](docs/usage.md)
- [Portable profiles and settings migration](docs/profiles.md)
- [Example profile](docs/examples/flow-profile.json) · [JSON schema](docs/profile.schema.json)
- [Fork replacement, backups and recovery](docs/usage.md#forks-and-recovery)
- [Security and limitations](docs/usage.md#security-and-limitations)
- [Build from source](docs/development.md)
- [Changelog](CHANGELOG.md) · [Releases](https://github.com/lgg/Flow.Launcher.Plugin.GitHubPluginManager/releases)

---

<h2 align="center">License</h2>

This project is licensed under the [MIT License](LICENSE).

Third-party dependencies and plugins managed by this application retain their own licenses.

---

<div align="center">
  <sub>Built for Flow Launcher · No GitHub account required for public repositories</sub>
</div>
