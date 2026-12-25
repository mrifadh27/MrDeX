#!/usr/bin/env python3
"""Checks that every GitHub Action used by this repository is pinned to a full commit SHA.

Rules (offline, always run):
  * every `uses:` in .github/workflows and .github/actions is `owner/repo[/path]@<40 lowercase hex>`
    or a local path (`./...`);
  * the SHA is followed by a `# vX.Y.Z` comment naming the release it was resolved from;
  * Docker references (`docker://`) are refused, because a tag is not an immutable pin.

With --remote the script also asks GitHub (git ls-remote, no token needed) whether the tag in the comment really
points at that commit, so a mistyped SHA or a comment that no longer matches is caught:
    python3 scripts/verify-action-pins.py --remote

Exit status 0 = all good, 1 = problems found.
"""
from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

USES = re.compile(r"^\s*(?:-\s+)?uses:\s*(?P<ref>\S+)(?:\s+#\s*(?P<comment>.*))?$")
PINNED = re.compile(r"^(?P<repo>[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)(?P<path>/[^@\s]+)?@(?P<sha>[0-9a-f]{40})$")
VERSION_COMMENT = re.compile(r"^(?P<tag>v\d+(?:\.\d+){0,2}(?:[-+][0-9A-Za-z.-]+)?)\b")


def workflow_files(root: Path) -> list[Path]:
    files: list[Path] = []
    for folder in (root / ".github" / "workflows", root / ".github" / "actions"):
        if folder.is_dir():
            files += sorted(p for p in folder.rglob("*") if p.suffix in {".yml", ".yaml"})
    return files


def remote_tags(repo: str, cache: dict[str, dict[str, str]]) -> dict[str, str]:
    if repo not in cache:
        out = subprocess.run(
            ["git", "ls-remote", "--tags", f"https://github.com/{repo}"],
            capture_output=True, text=True, timeout=90, check=False,
        )
        tags: dict[str, str] = {}
        if out.returncode == 0:
            for line in out.stdout.splitlines():
                sha, _, ref = line.partition("\t")
                name = ref.removeprefix("refs/tags/")
                if name.endswith("^{}"):
                    tags[name[:-3]] = sha  # the peeled commit wins over the tag object
                else:
                    tags.setdefault(name, sha)
        cache[repo] = tags
    return cache[repo]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--remote", action="store_true", help="also verify each SHA against the upstream tag")
    parser.add_argument("--root", default=str(Path(__file__).resolve().parent.parent))
    args = parser.parse_args()

    root = Path(args.root)
    files = workflow_files(root)
    if not files:
        print("No workflow files found.")
        return 1

    problems: list[str] = []
    checked = 0
    cache: dict[str, dict[str, str]] = {}
    for file in files:
        for number, line in enumerate(file.read_text(encoding="utf-8").splitlines(), start=1):
            if line.lstrip().startswith("#"):
                continue
            match = USES.match(line)
            if not match:
                continue
            ref = match.group("ref").strip("'\"")
            where = f"{file.relative_to(root)}:{number}"
            if ref.startswith("./"):
                continue
            checked += 1
            if ref.startswith("docker://"):
                problems.append(f"{where}: Docker references are not allowed ({ref})")
                continue
            pinned = PINNED.match(ref)
            if not pinned:
                problems.append(f"{where}: not pinned to a full commit SHA: {ref}")
                continue
            comment = (match.group("comment") or "").strip()
            version = VERSION_COMMENT.match(comment)
            if not version:
                problems.append(f"{where}: add a '# vX.Y.Z' comment naming the release of {pinned.group('repo')}")
                continue
            if args.remote:
                tags = remote_tags(pinned.group("repo"), cache)
                if not tags:
                    problems.append(f"{where}: could not list tags of {pinned.group('repo')} (network?)")
                elif tags.get(version.group("tag")) != pinned.group("sha"):
                    actual = tags.get(version.group("tag"), "no such tag")
                    problems.append(
                        f"{where}: {pinned.group('repo')} {version.group('tag')} is {actual}, but the workflow pins {pinned.group('sha')}"
                    )

    print(f"workflow files: {len(files)}, uses: lines checked: {checked}, problems: {len(problems)}"
          + (" (remote verified)" if args.remote else " (offline)"))
    for problem in problems:
        print("  " + problem)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
