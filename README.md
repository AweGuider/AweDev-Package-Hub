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

## Set up the consumer project

Initialize the consuming Unity project as a Git repository and commit its current packages manifest and lock file as a baseline. With that baseline in place, select Audio, Level Sequence, or a registered package in the Hub and choose **Install Stable**. Leave **Local repository** blank when you only need the published package.

Use **Project Update > Review Project Update** to inspect and select the dependency files. Type a commit message or choose the inline suggestion when the selected files contain only supported tagged installs or upgrades and their transitive lock changes. Commit both dependency files together so collaborators resolve the same revision.

## Add a custom package

In the Hub, open **Settings > Add Package** and enter the package ID, display name, repository URL, and published install tag. The new entry appears in the package list. Select it and choose **Install Stable**.

Use **Settings** to edit or remove a custom entry. The package ID identifies the entry. Removing a catalog entry leaves any installed dependency in the project.

## Develop and release a package

1. Clone the package repository and check out its development branch (`dev` by default) with the matching remote upstream. Set **Local repository** in its Hub entry, choose **Save Settings**, then **Use For Development**. Unity reads the package from that checkout.
2. Use **Review & Commit** to inspect and commit your package changes. Review outgoing commits before choosing **Push**.
3. For a release, start from a clean checkout with a release branch (`main` by default) that can fast-forward. Choose **Prepare Release**, select the new version, and review preflight and Unity validation. Resolve failed checks. For any Unity version marked **Not Run**, use **Override** only if you explicitly accept the missing evidence. Choose **Prepare Version**, review and commit the package manifest and any changelog edits, then review the exact ref updates and tag before confirming publication.
4. Watch the current checkpoint while the Hub publishes. If an operation stops, read the failed step, resolve the reported problem, and choose **Resume Release**.
5. After Unity resolves the published tag, follow **Review Project Update** to commit the consumer dependency files separately. To leave local development without publishing, choose **Return To Stable**.

## Move a package into another project

For a project that only consumes the package, install the same tag and review both dependency files. Register a custom package in each project where you need its Hub controls.

If the project already has an embedded copy, set up a clean checkout of the matching package repository first. Open the package in the Hub and use **Convert embedded copy** to review which project changes to transfer. After Unity switches to the checkout, review package-source changes in that repository. Publish the release or return to an existing stable tag, then review the consumer dependency files and any managed embedded deletions in **Project Update**.

## Develop the Hub locally

Clone the Hub repository. Close the Hub window before changing its source, then use **Window > Package Manager > + > Add package from disk** and select `package.json` from that checkout. After Unity finishes importing, reopen the Hub window.

The local `file:` entry is temporary. To return to a shareable dependency, use **Add package from git URL** with a published Hub tag and let Unity resolve the dependency before reviewing the manifest and lock file.

If Unity 2022.3 reports missing cached Hub source files (CS2001) after changing the Hub package source, close and reopen the consuming project. Unity then recompiles against the resolved source.
