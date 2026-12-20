# AweDev Package Hub

A Unity Editor package for installing, developing, and releasing reusable UPM packages. Open it through **Window > AweDev > Package Hub**.

Package Hub includes Audio and Level Sequence in its built-in catalog. It supports switching between tagged Git dependencies and local checkouts, reviewing and committing selected files, and releasing a package through confirmed, resumable Git steps. **Project Update** keeps consumer dependency commits separate from package repository commits.

![Package Hub Review & Commit with both dependency files selected, a colored diff, and a suggested message for two packages](Documentation~/images/project-update-review.png)

*Project Update reviews the consumer dependency files and offers an editable commit message for recognized tagged installs and upgrades.*

## Install from a Git tag

Use Unity 2022.3 or later with Git installed. Choose a published Hub tag in the repository's [tag list](https://github.com/AweGuider/AweDev-Package-Hub/tags).

1. Open **Window > Package Manager** in the consuming project.
2. Choose **+ > Add package from git URL** and enter the URL below for v0.4.0. To install another release, replace the tag after `#`.
3. Wait for Unity to finish importing the package, then open **Window > AweDev > Package Hub**.

```text
https://github.com/AweGuider/AweDev-Package-Hub.git#v0.4.0
```

A shared consumer install should keep the tagged dependency and Unity's matching lock file entry together.

## Install a package from the Hub

Initialize the consuming Unity project as a Git repository and commit its current packages manifest and lock file as a baseline.

1. Open **Window > AweDev > Package Hub** and select **AweDev Audio**, **AweDev Level Sequence**, or a registered package.
2. Check **Install version** and choose **Install Stable** under **Available action**. Leave **Local repository** blank for a stable install.
3. When the package shows **Stable**, use **Project Update > Review Project Update** to review and commit both dependency files together.

If **Install Stable** is missing and **Available action** reports unrelated dependency changes, finish reviewing those changes first, then refresh the Hub and select the package again.

## Commit suggestions

**Review & Commit** shows a suggested message or explains why one is unavailable. Click a suggestion to insert it, then edit it as needed. The Hub asks before replacing an existing draft.

- In **Project Update**, select both `manifest.json` and `packages-lock.json`. The Hub checks that the tagged dependencies match the resolved Git versions. For an upgrade of the Hub alone, the suggestion is `[Update : Package Hub] Upgraded Package Hub to v0.4.0` when installing this release.
- In a new or resumed release, include `package.json` to get a message using the prepared tag, for example `[Update : Level Sequence] Prepared v0.2.0`.
- In ordinary package review, select only `README.md`, `CHANGELOG.md` or files under `Documentation~/` for a documentation message. Already staged files count toward the selection.
- For source changes, write a message describing the behavior you changed.

## How it works

The Hub coordinates Git actions in the package repository and dependency changes in the consuming Unity project. Each repository gets its own commit.

```mermaid
flowchart TD
    hub["Package Hub in the Unity Editor"]
    repo["Package repository<br/>Source, dev, main, and release tags"]
    upm["Unity Package Manager<br/>Resolves the published tag"]
    project["Consumer repository<br/>Packages/manifest.json and Packages/packages-lock.json"]
    hub -->|"Review, commit, push, and release"| repo
    repo -->|"Publish a Git tag"| upm
    upm -->|"Resolve dependency and lock the revision"| project
    hub -->|"Project Update reviews and commits separately"| project
```

## Add a custom package

In the Hub, open **Settings > Add Package** and enter the package ID, display name, repository URL, and published install tag. The new entry appears in the package list. Select it and choose **Install Stable**.

Use **Settings** to edit or remove a custom entry. The package ID identifies the entry. Removing a catalog entry leaves any installed dependency in the project.

## Develop and release a package

1. Clone the package repository and check out its development branch (`dev` by default) with the matching remote upstream. Set **Local repository** in its Hub entry, choose **Save Settings**, then **Use For Development**. Unity reads the package from that checkout.
2. Use **Review & Commit** to inspect and commit your package changes. Review outgoing commits before choosing **Push**.
3. For a release, start from a clean checkout with a release branch (`main` by default) that can fast-forward. Choose **Prepare Release**, select the new version, and review preflight and Unity validation. Resolve failed checks. For any Unity version marked **Not Run**, use **Override** only if you explicitly accept the missing evidence. Choose **Prepare Version** to update `package.json`. Use **Review & Commit** to commit the version and any release documentation. Review the exact ref updates and tag before confirming publication.
4. Watch the current checkpoint while the Hub publishes. If an operation stops, read the failed step, resolve the reported problem, and choose **Resume Release**.
5. After Unity resolves the published tag, follow **Review Project Update** to commit the consumer dependency files separately. To leave local development without publishing, choose **Return To Stable**.

### Files you can include in a release

Commit source code and tests before choosing **Prepare Version**. From that point until publication, the release must include a change to the root `package.json`. It can also include the root `CHANGELOG.md`, the root `README.md`, and files anywhere under `Documentation~/`, including images.

After editing those files, choose **Refresh** in **Review & Commit**. Commit all pending release changes and make sure the checkout is clean. Package Hub checks the full diff since preparation, including both paths of a rename.

![Package Hub package details showing Stable, the Git source, and resolved version 0.1.1](Documentation~/images/stable-package.png)

*Stable shows the Git tag Unity resolved. Project Update stays pending until the consumer dependency changes are committed.*

## Move a package into another project

For a project that only consumes the package, install the same tag and review both dependency files. Register a custom package in each project where you need its Hub controls.

If the project already has an embedded copy, set up a clean checkout of the matching package repository first. Open the package in the Hub and use **Convert embedded copy** to review which project changes to transfer. After Unity switches to the checkout, review package-source changes in that repository. Publish the release or return to an existing stable tag, then review the consumer dependency files and any managed embedded deletions in **Project Update**.

## Develop the Hub locally

Clone the Hub repository. Close the Hub window before changing its source, then use **Window > Package Manager > + > Add package from disk** and select `package.json` from that checkout. After Unity finishes importing, reopen the Hub window.

The local `file:` entry is temporary. To return to a shareable dependency, use **Add package from git URL** with a published Hub tag and let Unity resolve the dependency before reviewing the manifest and lock file.

If Unity 2022.3 reports missing cached Hub source files (CS2001) after changing the Hub package source, close and reopen the consuming project. Unity then recompiles against the resolved source.
