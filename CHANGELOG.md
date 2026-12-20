# Changelog

## [0.4.0] - 2026-12-21

- Added commit suggestions for new and resumed releases, documentation-only package changes, and upgrades to Package Hub itself.
- Kept the **Suggested message** section visible when a suggestion is unavailable. It now explains missing selections, review blockers, and unsupported changes.
- Included already staged package files when deciding whether a documentation suggestion fits the commit.

## [0.3.0] - 2026-12-21

- Added the root `README.md` and files under `Documentation~/` to release review and publication checks.
- Kept the `package.json` version change mandatory and checked both sides of renames to catch unrelated changes.

## [0.2.0] - 2026-12-12

- Added editable Project Update commit-message suggestions for single and multiple tagged package changes.
- Improved Review & Commit layout, divider limits, and diff readability.
- Added release checkpoint progress and a direct route to Project Update after returning to Stable.
- Fixed recovery when Unity 2022.3 restores a cached Git package without reporting its hash.
- Documented installation, development, and release with Unity screenshots and a repository workflow diagram.

## [0.1.0]

- Added the Package Hub workflow for installing tagged dependencies, working in local package checkouts, and reviewing package and consumer commits.
- Added confirmed release execution with durable checkpoints and restart recovery.
- Added color-coded diffs to package and consumer commit review.
- Added editor controls to add, edit, and remove project-local catalog entries.
