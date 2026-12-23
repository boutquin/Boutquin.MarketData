#!/usr/bin/env python3
"""Verify pinned runner package bytes, identities, revisions and restore provenance."""

import argparse
import base64
import hashlib
import json
from pathlib import Path
import subprocess
import runpy
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PRIVATE_FEED = "https://nuget.pkg.github.com/boutquin/index.json"


def verify_archive(item, path):
    content = path.read_bytes()
    if "payloadSha256" in item:
        content = runpy.run_path(str(ROOT / "scripts/prepared-dependencies.py"))["verify"](item, path)
    elif hashlib.sha256(content).hexdigest() != item["sha256"]:
        raise ValueError(f"Package SHA-256 mismatch: {item['id']}")
    with zipfile.ZipFile(path) as archive:
        if "sealedPayloadSha256" in item:
            entries = archive.namelist()
            actual_payload = {n: hashlib.sha256(archive.read(n)).hexdigest()
                              for n in entries if n != ".signature.p7s"}
            if (len(entries) != len(set(entries)) or ".signature.p7s" not in entries
                    or actual_payload != item["sealedPayloadSha256"]):
                raise ValueError("Published payload differs from sealed candidate: " + item["id"])
        names = [n for n in archive.namelist() if n.endswith(".nuspec")]
        if len(names) != 1:
            raise ValueError("Expected exactly one package nuspec")
        elements = {el.tag.rsplit("}", 1)[-1]: el for el in ET.fromstring(archive.read(names[0])).iter()}
    if (elements["id"].text, elements["version"].text) != (item["id"], item["version"]):
        raise ValueError(f"Package identity mismatch: {item['id']}")
    repository = elements["repository"]
    if (repository.get("url"), repository.get("commit")) != (item["sourceRepository"], item["sourceCommit"]):
        raise ValueError(f"Package source revision mismatch: {item['id']}")
    return content


def verify_cached_package(item, packages, source):
    folder = packages / item["id"].lower() / item["version"].lower()
    content = verify_archive(item, folder / f"{item['id']}.{item['version']}.nupkg".lower())
    metadata = json.loads((folder / ".nupkg.metadata").read_text(encoding="utf-8"))
    actual = metadata["source"]
    matches = actual == source if source.startswith("https://") else Path(actual).resolve() == Path(source).resolve()
    if not matches:
        raise ValueError(f"Unexpected resolved package source: {item['id']}: {actual}")
    archive_hash = base64.b64encode(hashlib.sha512(content).digest()).decode()
    if (folder / f"{item['id']}.{item['version']}.nupkg.sha512".lower()).read_text().strip() != archive_hash:
        raise ValueError(f"Cached archive SHA-512 mismatch: {item['id']}")
    # Signed package content excludes the signature; the full archive hash includes it.
    if metadata["contentHash"] != item.get("contentHash", archive_hash):
        raise ValueError(f"Resolved package content mismatch: {item['id']}")
    return folder


def verify_mappings(lock):
    for filename in ("nuget.config", "nuget.ci.config"):
        config = ET.parse(ROOT / filename)
        sources = {e.get("key"): e.get("value") for e in config.findall(".//packageSources/add")}
        mappings = {e.get("key"): {p.get("pattern") for p in e.findall("package")}
                    for e in config.findall(".//packageSourceMapping/packageSource")}
        if mappings.get("runner-dependencies", set()) != {p["id"] for p in lock["packages"]}:
            raise ValueError("Private source mapping must contain only private package IDs")
        public_ids = {p["id"] for p in lock.get("publishedPackages", [])}
        if sources.get("nuget.org") != "https://api.nuget.org/v3/index.json" or not public_ids.issubset(mappings.get("nuget.org", set())):
            raise ValueError("Published packages require exact nuget.org mappings")
        private_ids = {p["id"] for p in lock.get("preparedPackages", [])}
        if (mappings.get("github", set()) != private_ids or private_ids.intersection(mappings.get("nuget.org", set()))
                or (private_ids and sources.get("github") != PRIVATE_FEED)):
            raise ValueError("Prepared packages require the exact private feed mapping")
        if set(sources) - {"nuget.org", "github"}:
            raise ValueError("Only nuget.org and the private feed may supply packages")


def verify(feed, packages=None):
    lock = json.loads((ROOT / "dependency-source.json").read_text(encoding="utf-8"))
    if lock.get("packages", [True]):
        head = subprocess.check_output(
            ["git", "-C", str(feed), "rev-parse", "HEAD"], text=True
        ).strip()
        if head != lock["revision"]:
            raise ValueError("Dependency source commit differs from the pinned revision")
        directory = (feed / lock.get("packageDirectory", "nuget")).resolve()
        manifest_path = (feed / lock.get("manifest", "manifest.json")).resolve()
        if not directory.is_relative_to(feed.resolve()) or not manifest_path.is_relative_to(feed.resolve()):
            raise ValueError("Dependency paths must remain inside the pinned checkout")
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        if lock.get("manifestSha256") and hashlib.sha256(manifest_path.read_bytes()).hexdigest() != lock["manifestSha256"]:
            raise ValueError("Pinned manifest SHA-256 mismatch")
        private_ids = {item["id"] for item in lock["packages"]}
        private_manifest = [item for item in manifest["packages"] if item["id"] in private_ids]
        if manifest["schema"] != 1 or private_manifest != lock["packages"]:
            raise ValueError("Dependency manifest differs from the consumer lock")
    else:
        head = "nuget.org"
        directory = feed
    pins = {
        (item.get("Include") or item.get("Update")): item.attrib["Version"]
        for item in ET.parse(ROOT / "Directory.Packages.props").iter("PackageVersion")
        if (item.get("Include") or item.get("Update")).startswith(("Boutquin.Storage.", "Boutquin.Numerics", "Boutquin.Domain"))
    }
    all_packages = lock["packages"] + lock.get("publishedPackages", []) + lock.get("preparedPackages", [])
    declared = {item["id"]: item["version"] for item in all_packages}
    verify_mappings(lock)
    if pins != declared or len(declared) != len(all_packages):
        raise ValueError("Dependency source identities differ from central package pins")
    files = {item["file"] for item in lock["packages"]}
    # Historical candidates remain available under their original immutable identities.
    if files and not files.issubset({p.name for p in directory.glob("*.nupkg")}):
        raise ValueError("Dependency source package inventory differs from the lock")
    resolved = set()
    if packages is not None:
        for project_root in (ROOT / "src", ROOT / "tests"):
            for project in project_root.rglob("*.csproj"):
                assets = json.loads((project.parent / "obj/project.assets.json").read_text(encoding="utf-8"))
                for identity in assets["libraries"]:
                    name, version = identity.rsplit("/", 1)
                    if name in declared:
                        if version != declared[name]:
                            raise ValueError(f"Unexpected resolved package version: {identity}")
                        resolved.add(name)
        if not resolved:
            raise ValueError("No pinned candidates found in solution restore assets")
    for item in lock["packages"]:
        if Path(item["file"]).name != item["file"]:
            raise ValueError("Package filename must be a basename")
        path = directory / item["file"]
        content = path.read_bytes()
        if hashlib.sha256(content).hexdigest() != item["sha256"]:
            raise ValueError(f"Package SHA-256 mismatch: {item['id']}")
        verify_archive(item, path)
        if packages is not None and item["id"] in resolved:
            verify_cached_package(item, packages, str(directory))
    for item in lock.get("publishedPackages", []):
        if item["packageSource"] != "https://api.nuget.org/v3/index.json":
            raise ValueError("Published Storage must resolve from nuget.org")
        if packages is not None and item["id"] in resolved:
            verify_cached_package(item, packages, item["packageSource"])
    prepared = runpy.run_path(str(ROOT / 'scripts/prepared-dependencies.py')) if lock.get('preparedPackages') else None
    for item in lock.get('preparedPackages', []):
        if prepared['candidate_feed']() is not None:
            verify_archive(item, prepared['candidate_feed']() / item['file'])
        if packages is not None and item['id'] in resolved:
            verify_cached_package(item, packages, prepared['source'](item))
    if prepared is not None and prepared["candidate_feed"]() is not None:
        head = "sealed prepared inputs + nuget.org"
    print(f"PASS: {len(declared)} original package identities and hashes; source {head}")
    if packages is not None:
        print(f"PASS: all {len(resolved)} referenced dependencies resolved from their verified sources")
        unused = sorted(set(declared) - resolved)
        if unused:
            print("Declared pins not referenced by this solution: " + ", ".join(unused))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "artifacts/dependency-source")
    parser.add_argument("--packages", type=Path)
    args = parser.parse_args()
    try:
        verify(args.feed.resolve(), args.packages)
    except (ValueError, OSError, KeyError, subprocess.CalledProcessError, zipfile.BadZipFile) as error:
        parser.exit(1, f"FAIL: {error}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
