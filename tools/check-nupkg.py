#!/usr/bin/env python3
"""Verify the NuGet packages produced by `dotnet pack Tsheet.slnx`.

Usage:
  python3 tools/check-nupkg.py <dir> --version <expected-version>

Checks:
  - Exactly the four library packages exist (no CLI, GUI, test, or stale packages).
  - Package ID, version, filename, Apache-2.0 license expression, description, and bundled NOTICE.
  - Expected lib/ target frameworks (Core/Formula/Binding: net10.0 + netstandard2.1; Xlsx: net10.0).
  - Positive dependency checks: Core -> Formula, Binding -> Core, Xlsx -> Core + Formula + ClosedXML
    (with internal dependency versions matching --version).
  - Negative dependency checks: Formula, Core, and Binding carry no ClosedXML dependency.
"""
import argparse
import pathlib
import sys
import xml.etree.ElementTree as ET
import zipfile

EXPECTED_PACKAGES = {
    "Tsheet.Formula": {
        "tfms": {"net10.0", "netstandard2.1"},
        "internal_deps": set(),
        "external_deps": set(),
    },
    "Tsheet.Core": {
        "tfms": {"net10.0", "netstandard2.1"},
        "internal_deps": {"Tsheet.Formula"},
        "external_deps": set(),
    },
    "Tsheet.Binding": {
        "tfms": {"net10.0", "netstandard2.1"},
        "internal_deps": {"Tsheet.Core"},
        "external_deps": set(),
    },
    "Tsheet.Xlsx": {
        "tfms": {"net10.0"},
        "internal_deps": {"Tsheet.Core", "Tsheet.Formula"},
        "external_deps": {"ClosedXML"},
    },
}

FORBIDDEN_ON_CORE_PACKAGES = ("ClosedXML",)


def local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def find_child(elem: ET.Element, name: str) -> ET.Element | None:
    for child in elem:
        if local_name(child.tag) == name:
            return child
    return None


def find_children(elem: ET.Element, name: str) -> list[ET.Element]:
    return [child for child in elem if local_name(child.tag) == name]


def normalize_tfm(raw: str) -> str:
    s = raw.strip().lower()
    if s.startswith(".netstandard"):
        return "netstandard" + s[len(".netstandard"):]
    if s.startswith(".netcoreappapp"):
        return "netcoreapp" + s[len(".netcoreappapp"):]
    if s.startswith("net") and not s.startswith("netstandard") and not s.startswith("netcoreapp"):
        return s
    return s


def fail(errors: list[str]) -> None:
    for err in errors:
        print(f"ERROR: {err}", file=sys.stderr)
    sys.exit(1)


def main() -> None:
    parser = argparse.ArgumentParser(description="Verify tsheet NuGet package outputs.")
    parser.add_argument("dir", type=pathlib.Path, help="Directory containing .nupkg files")
    parser.add_argument("--version", required=True, help="Expected package version")
    args = parser.parse_args()

    out_dir: pathlib.Path = args.dir
    expected_version: str = args.version

    if not out_dir.is_dir():
        fail([f"directory does not exist: {out_dir}"])

    errors: list[str] = []
    nupkgs = sorted(out_dir.glob("*.nupkg"))
    expected_filenames = {f"{pkg_id}.{expected_version}.nupkg" for pkg_id in EXPECTED_PACKAGES}
    actual_filenames = {p.name for p in nupkgs}

    extra = sorted(actual_filenames - expected_filenames)
    missing = sorted(expected_filenames - actual_filenames)
    if extra:
        errors.append(f"unexpected .nupkg file(s) in {out_dir}: {', '.join(extra)}")
    if missing:
        errors.append(f"missing expected .nupkg file(s) in {out_dir}: {', '.join(missing)}")

    if errors:
        fail(errors)

    summary_lines: list[str] = []
    for pkg_id, spec in EXPECTED_PACKAGES.items():
        path = out_dir / f"{pkg_id}.{expected_version}.nupkg"
        with zipfile.ZipFile(path, "r") as zf:
            names = set(zf.namelist())
            nuspec_names = [n for n in names if "/" not in n and n.endswith(".nuspec")]
            if len(nuspec_names) != 1:
                errors.append(f"{pkg_id}: expected 1 root .nuspec, found {nuspec_names}")
                continue
            nuspec_root = ET.fromstring(zf.read(nuspec_names[0]))
            metadata = find_child(nuspec_root, "metadata")
            if metadata is None:
                errors.append(f"{pkg_id}: .nuspec has no <metadata> element")
                continue

            # Identity and version
            actual_id = (find_child(metadata, "id").text or "").strip() if find_child(metadata, "id") is not None else ""
            if actual_id != pkg_id:
                errors.append(f"{pkg_id}: nuspec id is {actual_id!r}, expected {pkg_id!r}")

            actual_ver = (find_child(metadata, "version").text or "").strip() if find_child(metadata, "version") is not None else ""
            if actual_ver != expected_version:
                errors.append(f"{pkg_id}: nuspec version is {actual_ver!r}, expected {expected_version!r}")

            # Description, license, NOTICE
            desc_el = find_child(metadata, "description")
            desc_text = (desc_el.text or "").strip() if desc_el is not None else ""
            if not desc_text or desc_text == "Package Description":
                errors.append(f"{pkg_id}: missing or default <description> in nuspec")

            lic_el = find_child(metadata, "license")
            lic_type = lic_el.attrib.get("type", "") if lic_el is not None else ""
            lic_text = (lic_el.text or "").strip() if lic_el is not None else ""
            if lic_type != "expression" or lic_text != "Apache-2.0":
                errors.append(
                    f"{pkg_id}: expected <license type=\"expression\">Apache-2.0</license>, "
                    f"got type={lic_type!r} text={lic_text!r}"
                )

            if "NOTICE" not in names:
                errors.append(f"{pkg_id}: missing bundled NOTICE file at package root")

            # lib/ TFMs and main assembly
            lib_tfms: set[str] = set()
            for entry in names:
                parts = entry.split("/")
                if len(parts) >= 3 and parts[0] == "lib" and parts[1]:
                    lib_tfms.add(parts[1])

            if lib_tfms != spec["tfms"]:
                errors.append(
                    f"{pkg_id}: lib/ TFMs are {sorted(lib_tfms)}, expected {sorted(spec['tfms'])}"
                )
            for tfm in sorted(spec["tfms"]):
                expected_dll = f"lib/{tfm}/{pkg_id}.dll"
                if expected_dll not in names:
                    errors.append(f"{pkg_id}: missing {expected_dll}")

            # Dependencies
            deps_el = find_child(metadata, "dependencies")
            groups: dict[str, dict[str, str]] = {}
            if deps_el is not None:
                for ungrouped in find_children(deps_el, "dependency"):
                    dep_id = ungrouped.attrib.get("id", "")
                    errors.append(f"{pkg_id}: unexpected ungrouped dependency {dep_id!r}")
                for group in find_children(deps_el, "group"):
                    raw_tfm = group.attrib.get("targetFramework", "")
                    if not raw_tfm:
                        errors.append(f"{pkg_id}: dependency group missing targetFramework attribute")
                        continue
                    tfm = normalize_tfm(raw_tfm)
                    dep_map: dict[str, str] = {}
                    for dep in find_children(group, "dependency"):
                        dep_id = dep.attrib.get("id", "")
                        dep_ver = dep.attrib.get("version", "")
                        dep_map[dep_id] = dep_ver
                    groups[tfm] = dep_map

            expected_deps = spec["internal_deps"] | spec["external_deps"]
            extra_groups = sorted(set(groups) - spec["tfms"])
            for tfm in extra_groups:
                errors.append(
                    f"{pkg_id}: unexpected dependency group for TFM {tfm!r} "
                    f"(expected TFMs: {sorted(spec['tfms'])})"
                )

            if expected_deps:
                for tfm in sorted(spec["tfms"]):
                    if tfm not in groups:
                        errors.append(
                            f"{pkg_id}: missing dependency group for TFM {tfm!r} "
                            f"(found groups: {sorted(groups)})"
                        )
                        continue
                    dep_map = groups[tfm]
                    for int_dep in sorted(spec["internal_deps"]):
                        if int_dep not in dep_map:
                            errors.append(
                                f"{pkg_id} ({tfm}): missing internal dependency {int_dep!r}"
                            )
                        elif dep_map[int_dep] != expected_version:
                            errors.append(
                                f"{pkg_id} ({tfm}): internal dependency {int_dep!r} has version "
                                f"{dep_map[int_dep]!r}, expected {expected_version!r}"
                            )
                    for ext_dep in sorted(spec["external_deps"]):
                        if ext_dep not in dep_map:
                            errors.append(
                                f"{pkg_id} ({tfm}): missing external dependency {ext_dep!r}"
                            )

            # Exact dependency set check: reject any unexpected dependency on every group
            # (including packages whose expected_deps is empty, such as Tsheet.Formula).
            for tfm, dep_map in sorted(groups.items()):
                unexpected = sorted(set(dep_map) - expected_deps)
                for dep_id in unexpected:
                    if pkg_id != "Tsheet.Xlsx" and any(
                        dep_id.lower() == forbidden.lower()
                        for forbidden in FORBIDDEN_ON_CORE_PACKAGES
                    ):
                        errors.append(
                            f"{pkg_id} ({tfm}): forbidden dependency {dep_id!r} present"
                        )
                    else:
                        errors.append(
                            f"{pkg_id} ({tfm}): unexpected dependency {dep_id!r} present "
                            f"(allowed: {sorted(expected_deps)})"
                        )

            dep_desc = (
                ", ".join(
                    f"{tfm}:[{', '.join(f'{k}@{v}' for k, v in sorted(d.items())) or 'none'}]"
                    for tfm, d in sorted(groups.items())
                )
                or "none"
            )
            summary_lines.append(
                f"  {pkg_id} {actual_ver}  lib={sorted(lib_tfms)}  deps={dep_desc}"
            )

    if errors:
        fail(errors)

    print(f"OK: {len(EXPECTED_PACKAGES)} NuGet packages verified in {out_dir} (version {expected_version})")
    for line in summary_lines:
        print(line)
    print("  guards: Xlsx includes ClosedXML (positive); Formula/Core/Binding exclude ClosedXML (negative)")


if __name__ == "__main__":
    main()
