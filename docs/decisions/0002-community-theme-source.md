# Community theme source

The legacy Windows integration documents a reviewed three-payload archive and uses the DreamSkin.cc API. Its archive contract differs from the new manager's version 1 manifest and restricted CSS. No live source has been approved that publishes the new contract. Online acquisition stays disabled. Local ZIP and image import remain available.

An approved source must provide a fixed HTTPS catalog and download root on the same host. The catalog lists reviewed versions, expected byte lengths and SHA-256 digests. The app validates freshness, duplicates, version IDs, the exact download URL, digest and schema before committing an archive. It rejects redirects. The `dreamskin://apply?version=ver_…` handler extracts only a version identifier. An approved catalog and user confirmation are required before downloads. Import stops at the local library, where applying a theme remains a separate action.

- [DreamSkin.cc community gallery](https://dreamskin.cc/gallery)
