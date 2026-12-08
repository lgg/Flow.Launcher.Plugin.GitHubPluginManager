# Development

## Build and test

Requires the .NET 9 SDK and Windows for the Flow Launcher host plugin.

```powershell
dotnet run --project tests/Core.Tests/Core.Tests.csproj -c Release
dotnet run --project tests/Host.Tests/Host.Tests.csproj -c Release
dotnet build src/Plugin/Flow.Launcher.Plugin.GitHubPluginManager.csproj -c Release
dotnet publish src/Plugin/Flow.Launcher.Plugin.GitHubPluginManager.csproj -c Release --no-build -o package
```

The core is independent of the host API. The host-contract regression suite uses actual Flow API types and a simulated installer. See the [interactive acceptance checklist](manual-testing.md) for checks requiring a live Flow Launcher instance.

The release workflow verifies both test suites, manifest version, package files and SHA-256 before publishing. Release ZIPs use a stable asset filename for direct updates.

## Portable profile helper

The release workflow publishes the .NET 9 `src/ProfileRestore/ProfileRestore.csproj` helper self-contained for win-x64 and win-arm64 under `Restore/<rid>/`. Core and host regression suites include profile parsing, mixed native/GitHub deployment, pinned Git reads and offline restore/rollback. The helper accepts only a staged local request, never profile-supplied commands. Version metadata in the plugin manifest, plugin, core and helper projects must agree.

Open a draft pull request while developing if needed. The workflow validates non-draft PRs into `master` before merge (no release is published from the PR). A push to `master` runs the existing release build and publishes the matching new version after all checks pass. Use the ready-for-review transition only after code and regression coverage are complete.
