# Changelog fragments

Every pull request with a user-visible change adds **one new file** here instead of editing `CHANGELOG.md`. Two open
pull requests then never touch the same lines, so neither conflicts when the other is merged, and GitHub can bring a
branch up to date with **Update branch → Update with rebase**.

## Format

- Name: `<topic>.<category>.md`, for example `parser-robustness.fixed.md`. The topic is lowercase letters, digits and
  hyphens; the issue number is a good start (`32-parser-robustness.fixed.md`).
- Category: `added`, `changed`, `deprecated`, `removed`, `fixed` or `security`, as in
  [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
- Content: one or more Markdown list items, written as they will appear in `CHANGELOG.md`. Continuation lines are
  indented by two spaces. No headings.

```markdown
- The webhook parsers return null for a `rev` or `timestamp` that is not a number, instead of throwing (#32).
```

CI runs `python3 scripts/changelog.py check`.

## Release

Before tagging, the release pull request runs `python3 scripts/changelog.py collect`. It moves every fragment under
`## [Unreleased]` in `CHANGELOG.md`, sorted into the Keep a Changelog subsections, and deletes the fragments. Then the
`[Unreleased]` entries move under the new version as before (CONTRIBUTING.md, "Releases").
