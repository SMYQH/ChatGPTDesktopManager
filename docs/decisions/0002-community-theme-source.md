# Community theme source

DreamSkin.cc's published archive format uses `manifest.json`, `theme.json`, a `background.*` image, and `theme.css`. The manager's version 1 format stores the CSS and an optional `assets/` wallpaper path in `manifest.json`. The two layouts are incompatible. No live source has been approved that publishes the manager's format. Online acquisition stays disabled. Local ZIP and image import remain available. [Theme format](../THEMES.md)

An approved source must provide a fixed HTTPS catalog and download root on the same host. The catalog lists reviewed versions, expected byte lengths and SHA-256 digests. The app validates freshness, version IDs, the exact download URL, digest and schema before committing an archive. It rejects duplicate JSON fields, duplicate theme IDs, duplicate version IDs and redirects. The `dreamskin://apply?version=ver_…` handler extracts only a version identifier. An approved catalog and user confirmation are required before downloads. Import stops at the local library, where applying a theme remains a separate action.

- [DreamSkin.cc community gallery](https://dreamskin.cc/gallery)
- [DreamSkin.cc theme format](https://dreamskin.cc/llms-theme.txt)
