#!/usr/bin/env python3
"""Stages, stamps, and validates the Unity UPM package for com.omnibuf.unity."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import sys
import tarfile
from pathlib import Path

PACKAGE_NAME = "com.omnibuf.unity"


def deterministic_guid(rel_path: str) -> str:
    """Returns a stable 32-char lowercase hex Unity GUID for a package-relative path."""
    digest = hashlib.sha256(f"{PACKAGE_NAME}:{rel_path}".encode("utf-8")).hexdigest()
    return digest[:32]


def render_folder_meta(rel_path: str) -> str:
    return (
        "fileFormatVersion: 2\n"
        f"guid: {deterministic_guid(rel_path)}\n"
        "folderAsset: yes\n"
        "DefaultImporter:\n"
        "  externalObjects: {}\n"
        "  userData: \n"
        "  assetBundleName: \n"
        "  assetBundleVariant: \n"
    )


def render_text_meta(rel_path: str) -> str:
    return (
        "fileFormatVersion: 2\n"
        f"guid: {deterministic_guid(rel_path)}\n"
        "TextScriptImporter:\n"
        "  externalObjects: {}\n"
        "  userData: \n"
        "  assetBundleName: \n"
        "  assetBundleVariant: \n"
    )


def render_runtime_plugin_meta(rel_path: str) -> str:
    return (
        "fileFormatVersion: 2\n"
        f"guid: {deterministic_guid(rel_path)}\n"
        "PluginImporter:\n"
        "  externalObjects: {}\n"
        "  serializedVersion: 2\n"
        "  iconMap: {}\n"
        "  executionOrder: {}\n"
        "  defineConstraints: []\n"
        "  isPreloaded: 0\n"
        "  isOverridable: 0\n"
        "  isExplicitlyReferenced: 0\n"
        "  validateReferences: 1\n"
        "  platformData:\n"
        "  - first:\n"
        "      Any: \n"
        "    second:\n"
        "      enabled: 1\n"
        "      settings: {}\n"
        "  userData: \n"
        "  assetBundleName: \n"
        "  assetBundleVariant: \n"
    )


def render_roslyn_analyzer_meta(rel_path: str) -> str:
    return (
        "fileFormatVersion: 2\n"
        f"guid: {deterministic_guid(rel_path)}\n"
        "labels:\n"
        "- RoslynAnalyzer\n"
        "PluginImporter:\n"
        "  externalObjects: {}\n"
        "  serializedVersion: 2\n"
        "  iconMap: {}\n"
        "  executionOrder: {}\n"
        "  defineConstraints: []\n"
        "  isPreloaded: 0\n"
        "  isOverridable: 0\n"
        "  isExplicitlyReferenced: 0\n"
        "  validateReferences: 1\n"
        "  platformData:\n"
        "  - first:\n"
        "      Any: \n"
        "    second:\n"
        "      enabled: 0\n"
        "      settings: {}\n"
        "  - first:\n"
        "      Editor: Editor\n"
        "    second:\n"
        "      enabled: 0\n"
        "      settings:\n"
        "        DefaultValueInitialized: true\n"
        "  userData: \n"
        "  assetBundleName: \n"
        "  assetBundleVariant: \n"
    )


def verify_meta_files(root: Path) -> int:
    """Verifies every file and folder under root has a unique, matching .meta file."""
    guid_re = re.compile(r"^guid:\s*([0-9a-f]{32})\s*$", re.MULTILINE)
    seen_guids: dict[str, Path] = {}
    asset_count = 0

    for entry in sorted(root.rglob("*")):
        rel = entry.relative_to(root).as_posix()
        if entry.name.endswith(".meta"):
            target = entry.with_name(entry.name[:-5])
            if not target.exists():
                raise RuntimeError(f"Orphan Unity .meta file without asset: {rel}")
            text = entry.read_text(encoding="utf-8")
            m = guid_re.search(text)
            if not m:
                raise RuntimeError(f"Invalid or missing 32-hex guid in {rel}")
            guid = m.group(1)
            if guid in seen_guids:
                raise RuntimeError(f"Duplicate Unity GUID {guid} in {rel} and {seen_guids[guid]}")
            seen_guids[guid] = entry
        else:
            meta = entry.with_name(entry.name + ".meta")
            if not meta.exists():
                raise RuntimeError(f"Missing Unity .meta file for asset: {rel}")
            asset_count += 1

    return asset_count


def main() -> int:
    parser = argparse.ArgumentParser(description="Stage and validate com.omnibuf.unity UPM package.")
    parser.add_argument("--version", default="", help="Optional semver version to stamp into package.json")
    parser.add_argument("--out", default="artifacts/upm/com.omnibuf.unity", help="Staged UPM output directory")
    parser.add_argument("--tarball", default="", help="Optional .tgz output path for npm/UPM distribution")
    args = parser.parse_args()

    repo_root = Path(__file__).resolve().parent.parent
    src_pkg = repo_root / "Packages" / PACKAGE_NAME
    out_dir = (repo_root / args.out).resolve()

    core_dll = repo_root / "src/OmniBuf.Unity.Core/bin/Release/netstandard2.1/OmniBuf.Unity.Core.dll"
    core_xml = repo_root / "src/OmniBuf.Unity.Core/bin/Release/netstandard2.1/OmniBuf.Unity.Core.xml"
    gen_dll = repo_root / "src/OmniBuf.Unity.SourceGenerator/bin/Release/netstandard2.0/OmniBuf.Unity.SourceGenerator.dll"

    for artifact in (core_dll, core_xml, gen_dll):
        if not artifact.is_file():
            print(f"Missing compiled binary: {artifact}", file=sys.stderr)
            return 1

    if out_dir.exists():
        shutil.rmtree(out_dir)

    shutil.copytree(src_pkg, out_dir)

    plugins_dir = out_dir / "Plugins"
    analyzers_dir = out_dir / "Analyzers"
    plugins_dir.mkdir(parents=True, exist_ok=True)
    analyzers_dir.mkdir(parents=True, exist_ok=True)

    # Ensure folder .meta files exist for Plugins and Analyzers
    if not (out_dir / "Plugins.meta").is_file():
        (out_dir / "Plugins.meta").write_text(render_folder_meta("Plugins"), encoding="utf-8")
    if not (out_dir / "Analyzers.meta").is_file():
        (out_dir / "Analyzers.meta").write_text(render_folder_meta("Analyzers"), encoding="utf-8")

    # Copy top-level documentation with matching .meta files
    for doc_name in ("LICENSE", "README.md"):
        shutil.copy2(repo_root / doc_name, out_dir / doc_name)
        (out_dir / f"{doc_name}.meta").write_text(render_text_meta(doc_name), encoding="utf-8")

    # Copy netstandard2.1 core runtime DLL + XML docs + Unity PluginImporter .meta
    shutil.copy2(core_dll, plugins_dir / "OmniBuf.Unity.Core.dll")
    (plugins_dir / "OmniBuf.Unity.Core.dll.meta").write_text(
        render_runtime_plugin_meta("Plugins/OmniBuf.Unity.Core.dll"),
        encoding="utf-8",
    )
    shutil.copy2(core_xml, plugins_dir / "OmniBuf.Unity.Core.xml")
    (plugins_dir / "OmniBuf.Unity.Core.xml.meta").write_text(
        render_text_meta("Plugins/OmniBuf.Unity.Core.xml"),
        encoding="utf-8",
    )

    # Copy netstandard2.0 Roslyn Source Generator DLL + RoslynAnalyzer .meta
    shutil.copy2(gen_dll, analyzers_dir / "OmniBuf.Unity.SourceGenerator.dll")
    (analyzers_dir / "OmniBuf.Unity.SourceGenerator.dll.meta").write_text(
        render_roslyn_analyzer_meta("Analyzers/OmniBuf.Unity.SourceGenerator.dll"),
        encoding="utf-8",
    )

    # Stamp version into package.json when provided
    pkg_json_path = out_dir / "package.json"
    pkg_data = json.loads(pkg_json_path.read_text(encoding="utf-8"))
    version = args.version.strip().lstrip("v") or os.environ.get("VERSION", "").strip().lstrip("v")
    if version:
        pkg_data["version"] = version
        pkg_json_path.write_text(json.dumps(pkg_data, indent=2) + "\n", encoding="utf-8")
    final_version = pkg_data["version"]

    asset_count = verify_meta_files(out_dir)
    print(f"Packed Unity UPM package {PACKAGE_NAME}@{final_version} at {out_dir} ({asset_count} assets verified with .meta files)")

    if args.tarball:
        tar_path = (repo_root / args.tarball).resolve()
        tar_path.parent.mkdir(parents=True, exist_ok=True)
        with tarfile.open(tar_path, "w:gz") as tf:
            for item in sorted(out_dir.rglob("*")):
                arcname = f"package/{item.relative_to(out_dir).as_posix()}"
                tf.add(item, arcname=arcname, recursive=False)
        print(f"Created UPM tarball at {tar_path}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
