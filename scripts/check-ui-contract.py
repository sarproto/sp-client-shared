#!/usr/bin/env python3
"""Fail when a platform head hardcodes text that belongs to the shared UiContract.

Run from a client repository root:
    python3 shared/scripts/check-ui-contract.py --repo .
"""
from __future__ import annotations

import argparse
import html
import pathlib
import re
import sys


def contract_texts(shared_root: pathlib.Path) -> list[str]:
    source = (shared_root / "src/Saturn.Presentation/UiContract.cs").read_text(encoding="utf-8")
    texts_block = source.split("public static class Texts", 1)[1].split("public static class Palette", 1)[0]
    return re.findall(r'public const string \w+ = "([^"]*)";', texts_block)


def iter_sources(repo: pathlib.Path):
    for path in repo.rglob("*"):
        if not path.is_file() or path.suffix not in {".cs", ".xaml", ".axaml"}:
            continue
        parts = set(path.parts)
        if parts & {"bin", "obj", ".git", "shared"}:
            continue
        yield path


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", action="append", required=True, type=pathlib.Path)
    args = parser.parse_args()

    shared_root = pathlib.Path(__file__).resolve().parent.parent
    texts = contract_texts(shared_root)
    failures: list[str] = []

    for repo in args.repo:
        repo = repo.resolve()
        sources = list(iter_sources(repo))
        combined = "\n".join(path.read_text(encoding="utf-8", errors="ignore") for path in sources)
        for text in texts:
            needle = f'"{text}"'
            for path in sources:
                content = path.read_text(encoding="utf-8", errors="ignore")
                if path.suffix in {".xaml", ".axaml"}:
                    content = html.unescape(content)
                if needle in content:
                    failures.append(f"{path.relative_to(repo)}: hardcoded shared UI text {needle}; use UiContract/ViewModel")
        if "UiContract" not in combined and "HeroTitle" not in combined:
            failures.append(f"{repo.name}: platform head does not reference the shared UI contract")

    if failures:
        print("UI contract violations:", file=sys.stderr)
        for failure in failures:
            print(f"  - {failure}", file=sys.stderr)
        return 1
    print(f"UI contract OK for {len(args.repo)} repositor{'y' if len(args.repo) == 1 else 'ies'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
