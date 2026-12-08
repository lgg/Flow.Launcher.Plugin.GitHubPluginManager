# Windows / Flow Launcher acceptance checklist

Run on a disposable Flow Launcher profile first, then on a normal profile. Do not test arbitrary untrusted packages. The automated test suite runs against the core library, fake HTTP handler and simulated host; it does not simulate the live Flow UI or native installer.

- Install the manager from its release ZIP in Flow Launcher 2.1.0+, restart, query ghpm and verify its icon/menu.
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
