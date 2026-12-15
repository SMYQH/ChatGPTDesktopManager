# Security

The manager checks Windows package trust, package identity, publisher, version and architecture before deploying a ChatGPT update. Its download client accepts the fixed official origins. Local and community theme archives share a restrictive parser, size limits and image validation.

Using in-app appearance requests a local, unauthenticated Chromium debugger. Other software on the same computer can connect while it is open. The manager keeps the debugger warning and **Restore official appearance** above its scrolling pages. Restore removes the injected theme and never restarts ChatGPT. To close the debugger, save your work, fully exit ChatGPT (including the tray process), then use **Restore official appearance** again. Local import and preview can run independently of the debugger.

If ChatGPT blocks theme startup, **Force close ChatGPT** in Appearance first asks you to save work. Force close can discard unsaved content. Cancel leaves the session unchanged. After confirmation the manager checks the official Store package, session, executable path, creation time and live process handle. It waits for background processes to exit before retrying with the current profile and selected theme. Unverified closure stops the retry. The manager stays open.

Closing the manager window during a theme session keeps the debugger running in ChatGPT. The tray's **Exit** command checks for remaining ChatGPT processes before clearing the recovery record. **Force close ChatGPT and exit** requires confirmation and targets verified ChatGPT processes in the current Windows session. If the manager cannot confirm closure, it retains the warning and recovery record.

The manager keeps two local activity logs of up to 128 KiB each. The activity preview and the clipboard report use the same sanitized records. **Issues only** filters the preview. **Copy full report** includes both logs and adds the manager and ChatGPT versions, Windows version, architecture and manager mode.

Log entries contain allowlisted stages and outcomes, bounded numeric measurements, package versions and Windows deployment error codes. A failed network operation can include an HTTP status from 400 to 599 or one of five categories (`dns`, `tls`, `proxy`, `connection`, `interrupted`). Chat content, profile files, tokens, URLs, absolute paths and raw exception messages are excluded.

The uninstall dialog defaults to preserving local ChatGPT data. If Windows cannot preserve the data, removal stops. Deleting local data requires selecting the cleanup option and confirming a second dialog.

Report suspected vulnerabilities privately to the repository maintainer. Include the manager version, Windows build, architecture and a minimal reproduction with personal data removed.
