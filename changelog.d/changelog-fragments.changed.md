- Changelog entries are fragments: a pull request adds one file in `changelog.d/` instead of editing `CHANGELOG.md`,
  so open pull requests no longer conflict in the changelog and GitHub can update a branch with a rebase.
  `scripts/changelog.py check` runs in CI, `scripts/changelog.py collect` moves the fragments into `CHANGELOG.md` at
  release. `scripts/apply-repo-settings.sh` turns on the Update branch button and lists `infra` among the required
  checks (#50).
