#!/usr/bin/env python3
"""
Changelog fragments (changelog.d/README.md): every pull request adds its own file instead of editing CHANGELOG.md, so
two open pull requests never conflict in the changelog and GitHub can update a branch with a rebase.

    python3 scripts/changelog.py check     # CI: every fragment has a valid name and content
    python3 scripts/changelog.py collect   # release: move the fragments under [Unreleased] in CHANGELOG.md

A fragment is changelog.d/<topic>.<category>.md, where category is one of added, changed, deprecated, removed, fixed,
security (Keep a Changelog). Its content is one or more Markdown list items ("- ..."), continuation lines indented.
Standard library only.
"""

import argparse
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
FRAGMENTS = ROOT / "changelog.d"
CHANGELOG = ROOT / "CHANGELOG.md"
CATEGORIES = ["added", "changed", "deprecated", "removed", "fixed", "security"]
NAME = re.compile(r"^[a-z0-9][a-z0-9-]*\.(" + "|".join(CATEGORIES) + r")\.md$")
UNRELEASED = re.compile(r"^##\s*\[Unreleased\]\s*$", re.IGNORECASE)


def fragments():
    return sorted(path for path in FRAGMENTS.glob("*.md") if path.name != "README.md")


def problems(path):
    found = []
    if not NAME.match(path.name):
        found.append(f"{path.name}: name must be <topic>.<category>.md with category one of {', '.join(CATEGORIES)}")
    lines = path.read_text(encoding="utf-8").strip("\n").splitlines()
    if not lines:
        found.append(f"{path.name}: is empty")
    elif not lines[0].startswith("- "):
        found.append(f"{path.name}: must start with a list item ('- ')")
    for number, line in enumerate(lines[1:], start=2):
        if line and not (line.startswith("- ") or line.startswith("  ")):
            found.append(f"{path.name}:{number}: continuation lines are indented by two spaces")
        if line.startswith("#"):
            found.append(f"{path.name}:{number}: no headings; the category comes from the file name")
    return found


def check():
    errors = [problem for path in fragments() for problem in problems(path)]
    for error in errors:
        print(f"error: {error}", file=sys.stderr)
    print(f"{len(fragments())} changelog fragment(s), {len(errors)} error(s)")
    return 1 if errors else 0


def unreleased_bounds(lines):
    """Index of the [Unreleased] heading and of the line where the next version section starts."""
    start = next((i for i, line in enumerate(lines) if UNRELEASED.match(line)), None)
    if start is None:
        raise SystemExit("error: CHANGELOG.md has no '## [Unreleased]' section")
    end = next((i for i in range(start + 1, len(lines)) if lines[i].startswith("## ")), len(lines))
    return start, end


def collect():
    if check() != 0:
        return 1
    paths = fragments()
    if not paths:
        print("nothing to collect")
        return 0

    entries = {category: [] for category in CATEGORIES}
    for path in paths:
        category = NAME.match(path.name).group(1)
        entries[category].extend(path.read_text(encoding="utf-8").strip("\n").splitlines())

    lines = CHANGELOG.read_text(encoding="utf-8").splitlines()
    start, end = unreleased_bounds(lines)
    section = lines[start + 1:end]

    # Existing subsections of [Unreleased], in order, with their lines.
    subsections = {}
    preamble = []
    current = None
    for line in section:
        heading = re.match(r"^###\s+(\w+)\s*$", line)
        if heading and heading.group(1).lower() in CATEGORIES:
            current = heading.group(1).lower()
            subsections.setdefault(current, [])
        elif current is None:
            preamble.append(line)
        else:
            subsections[current].append(line)

    rebuilt = [line for line in preamble if line.strip()]
    for category in CATEGORIES:
        body = [line for line in subsections.get(category, [])]
        while body and not body[-1].strip():
            body.pop()
        while body and not body[0].strip():
            body.pop(0)
        body.extend(entries[category])
        if body:
            rebuilt += ["", f"### {category.capitalize()}", "", *body]
    rebuilt.append("")

    CHANGELOG.write_text("\n".join(lines[:start + 1] + rebuilt + lines[end:]) + "\n", encoding="utf-8")
    for path in paths:
        path.unlink()
    print(f"collected {len(paths)} fragment(s) into CHANGELOG.md")
    return 0


def main():
    parser = argparse.ArgumentParser(description="Check or collect the changelog fragments in changelog.d/.")
    parser.add_argument("command", choices=["check", "collect"])
    args = parser.parse_args()
    return check() if args.command == "check" else collect()


if __name__ == "__main__":
    sys.exit(main())
