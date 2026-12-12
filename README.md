# AweDev Package Hub

A Unity Editor package for installing, developing, and releasing reusable UPM packages. Open it through **Window > AweDev > Package Hub**.

Package Hub includes Audio and Level Sequence in its built-in catalog. It supports switching between tagged Git dependencies and local checkouts, reviewing and committing selected files, and releasing a package through confirmed, resumable Git steps. **Project Update** keeps consumer dependency commits separate from package repository commits.

## Install from a Git tag

Use Unity 2022.3 or later with Git installed. Choose a published Hub tag in the repository's [tag list](https://github.com/AweGuider/AweDev-Package-Hub/tags).

1. Open **Window > Package Manager** in the consuming project.
2. Choose **+ > Add package from git URL** and enter the following URL with the published tag in place of `TAG`.
3. Wait for Unity to finish importing the package, then open **Window > AweDev > Package Hub**.

```text
https://github.com/AweGuider/AweDev-Package-Hub.git#TAG
```

A shared consumer install should keep the tagged dependency and Unity's matching lock file entry together.

## Add a custom package

In the Hub, open **Settings > Add Package** and enter the package ID, display name, repository URL, and published install tag. The new entry appears in the package list. Select it and choose **Install Stable**.

Use **Settings** to edit or remove a custom entry. The package ID identifies the entry. Removing a catalog entry leaves any installed dependency in the project.

## Develop the Hub locally

Clone the Hub repository. Close the Hub window before changing its source, then use **Window > Package Manager > + > Add package from disk** and select `package.json` from that checkout. After Unity finishes importing, reopen the Hub window.

The local `file:` entry is temporary. To return to a shareable dependency, use **Add package from git URL** with a published Hub tag and let Unity resolve the dependency before reviewing the manifest and lock file.

If Unity 2022.3 reports missing cached Hub source files (CS2001) after changing the Hub package source, close and reopen the consuming project. Unity then recompiles against the resolved source.
