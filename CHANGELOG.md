# Changelog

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
