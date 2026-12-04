# AweDev Package Hub

A private, editor-only Unity package for managing reusable UPM packages from one window.

Open the Hub through `Window > AweDev > Package Hub`.

The first implementation supports:

- built-in AweDev packages and project-local custom entries;
- Stable and Local Development dependency modes;
- local repository status, explicit file review, commits, and normal pushes;
- separate consumer dependency commits;
- dry-run release validation and planning;
- protection when stable package source is opened through Unity.

The Hub never force-pushes, rewrites tags, bypasses hooks, stores credentials, or silently stages all changes.

## Install for local development

Add the repository as a local package through Unity Package Manager or add this dependency to the consuming project's manifest:

```json
"com.awedev.package-hub": "file:../../../com.awedev.package-hub"
```

The relative path depends on the consuming project's location.
