#!/usr/bin/env python3
"""Check the packages that scripts/pack.sh builds.

It reads artifacts/packages (or the folder in the first argument), prints one line per check,
and exits with 1 if any check fails. It uses the standard library only.
"""
from __future__ import annotations

import re
import struct
import subprocess
import sys
import zipfile
from pathlib import Path
from xml.etree import ElementTree as ET

ROOT = Path(__file__).resolve().parent.parent
FOLDER = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "artifacts" / "packages"
NS = "{http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd}"
TFM = "net10.0"
REPO_URL = "https://github.com/justinbarias/Graphiti.Net"
PACKAGES = {
    "Graphiti.Net": {"project": "src/Graphiti.Net/Graphiti.Net.csproj", "dir": "src/Graphiti.Net", "extra_dlls": ["Graphiti.Net.PyCompat"]},
    "Graphiti.Net.Neo4j": {"project": "src/Graphiti.Net.Neo4j/Graphiti.Net.Neo4j.csproj", "dir": "src/Graphiti.Net.Neo4j", "extra_dlls": []},
    "Graphiti.Net.SqlServer": {"project": "src/Graphiti.Net.SqlServer/Graphiti.Net.SqlServer.csproj", "dir": "src/Graphiti.Net.SqlServer", "extra_dlls": []},
}
ROOT_FILES = ["NOTICE", "THIRD-PARTY-NOTICES.txt"]

failures = 0


def check(name: str, ok: bool, detail: str = "") -> None:
    global failures
    if not ok:
        failures += 1
    print(f"{'ok  ' if ok else 'FAIL'} {name}" + (f": {detail}" if detail and not ok else ""))


def version() -> str:
    text = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    return re.search(r"<Version>([^<]+)</Version>", text).group(1)


def central_versions() -> dict[str, str]:
    text = (ROOT / "Directory.Packages.props").read_text(encoding="utf-8")
    return dict(re.findall(r'<PackageVersion Include="([^"]+)" Version="([^"]+)"', text))


def package_references(project: str) -> list[str]:
    text = (ROOT / project).read_text(encoding="utf-8")
    return re.findall(r'<PackageReference Include="([^"]+)"', text)


def entries(path: Path) -> dict[str, bytes]:
    with zipfile.ZipFile(path) as z:
        return {n: z.read(n) for n in z.namelist() if not n.endswith("/")}


def content_files(files: dict[str, bytes]) -> set[str]:
    """The files that the project adds, without the package plumbing."""
    skip = ("_rels/", "package/", "[Content_Types].xml")
    return {n for n in files if not n.startswith(skip) and not n.endswith(".nuspec")}


def nuspec(files: dict[str, bytes]) -> ET.Element:
    name = next(n for n in files if n.endswith(".nuspec"))
    return ET.fromstring(files[name].decode("utf-8-sig"))


def dll_pdb_id(data: bytes) -> bytes:
    """The identity of the PDB that a DLL names: the GUID of its CodeView entry and the time stamp of that entry."""
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    sections, opt_size = struct.unpack_from("<H", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
    opt = pe + 24
    directories = opt + (112 if struct.unpack_from("<H", data, opt)[0] == 0x20B else 96)
    rva, size = struct.unpack_from("<II", data, directories + 6 * 8)
    for i in range(sections):
        _, start, raw_size, raw = struct.unpack_from("<IIII", data, opt + opt_size + i * 40 + 8)
        if start <= rva < start + raw_size:
            for entry in range(raw + rva - start, raw + rva - start + size, 28):
                stamp, kind, pointer = data[entry + 4:entry + 8], struct.unpack_from("<I", data, entry + 12)[0], struct.unpack_from("<I", data, entry + 24)[0]
                if kind == 2 and data[pointer:pointer + 4] == b"RSDS":
                    return data[pointer + 4:pointer + 20] + stamp
    return b"no PDB in the DLL"


def pdb_id(data: bytes) -> bytes:
    """The identity of a portable PDB: the first 20 bytes of its stream #Pdb."""
    if data[:4] != b"BSJB":
        return b"no portable PDB"
    at = 16 + struct.unpack_from("<I", data, 12)[0]
    count = struct.unpack_from("<H", data, at + 2)[0]
    at += 4
    for _ in range(count):
        offset = struct.unpack_from("<I", data, at)[0]
        end = data.index(b"\0", at + 8)
        if data[at + 8:end] == b"#Pdb":
            return data[offset:offset + 20]
        at = at + 8 + (end - at - 8) // 4 * 4 + 4
    return b"no stream #Pdb"


def head_commit() -> str:
    return subprocess.run(["git", "rev-parse", "HEAD"], cwd=ROOT, capture_output=True, text=True, check=True).stdout.strip()


def main() -> int:
    ver = version()
    commit = head_commit()
    expected_names = sorted(f"{p}.{ver}.{ext}" for p in PACKAGES for ext in ("nupkg", "snupkg"))
    found = sorted(p.name for p in FOLDER.glob("*") if p.suffix in (".nupkg", ".snupkg"))
    check(f"{len(PACKAGES)} nupkg and {len(PACKAGES)} snupkg with the version " + ver, found == expected_names, f"found {found}")
    if found != expected_names:
        return 1

    central = central_versions()
    for pid, info in PACKAGES.items():
        nupkg = entries(FOLDER / f"{pid}.{ver}.nupkg")
        snupkg = entries(FOLDER / f"{pid}.{ver}.snupkg")

        want = {f"lib/{TFM}/{pid}.dll", f"lib/{TFM}/{pid}.xml", "README.md", "icon.png", *ROOT_FILES}
        want |= {f"lib/{TFM}/{d}.dll" for d in info["extra_dlls"]}
        got = content_files(nupkg)
        check(f"{pid}: file list of the nupkg", got == want, f"missing {sorted(want - got)}, extra {sorted(got - want)}")

        want_symbols = {f"lib/{TFM}/{pid}.pdb"} | {f"lib/{TFM}/{d}.pdb" for d in info["extra_dlls"]}
        got_symbols = content_files(snupkg)
        check(f"{pid}: file list of the snupkg (PDBs)", got_symbols == want_symbols, f"missing {sorted(want_symbols - got_symbols)}, extra {sorted(got_symbols - want_symbols)}")

        has_pycompat_dll = any("PyCompat" in n and n.endswith(".dll") for n in nupkg)
        check(f"{pid}: PyCompat.dll {'inside' if info['extra_dlls'] else 'not inside'} the nupkg", has_pycompat_dll == bool(info["extra_dlls"]))

        meta = nuspec(nupkg).find(f"{NS}metadata")
        deps = {d.get("id"): d.get("version") for d in meta.iter(f"{NS}dependency")}
        if pid == "Graphiti.Net":
            want_deps = {ref: central[ref] for ref in package_references(info["project"])}
        else:
            # A driver package needs the exact version of Graphiti.Net, and each package that its project names.
            want_deps = {"Graphiti.Net": f"[{ver}]", **{ref: central[ref] for ref in package_references(info["project"])}}
        check(f"{pid}: nuspec dependencies", deps == want_deps, f"got {deps}, want {want_deps}")
        check(f"{pid}: no PyCompat dependency", not any("PyCompat" in d for d in deps))

        def text(tag: str) -> str | None:
            node = meta.find(f"{NS}{tag}")
            return None if node is None else node.text

        lic = meta.find(f"{NS}license")
        check(f"{pid}: license expression Apache-2.0", lic is not None and lic.get("type") == "expression" and lic.text == "Apache-2.0")
        check(f"{pid}: readme and icon metadata", text("readme") == "README.md" and text("icon") == "icon.png")
        check(f"{pid}: project URL", text("projectUrl") == REPO_URL)
        repo = meta.find(f"{NS}repository")
        check(f"{pid}: repository URL and commit", repo is not None and repo.get("type") == "git" and repo.get("url") == REPO_URL and repo.get("commit") == commit, f"commit {None if repo is None else repo.get('commit')}, head {commit}")

        same = {
            "README.md": ROOT / info["dir"] / "README.md",
            "icon.png": ROOT / "assets" / "icon.png",
            **{n: ROOT / n for n in ROOT_FILES},
        }
        for inner, outer in same.items():
            check(f"{pid}: {inner} equals {outer.relative_to(ROOT)}", nupkg.get(inner) == outer.read_bytes())

        source_link = f"https://raw.githubusercontent.com/justinbarias/Graphiti.Net/{commit}/*".encode()
        for name in [pid, *info["extra_dlls"]]:
            dll, pdb = nupkg.get(f"lib/{TFM}/{name}.dll", b""), snupkg.get(f"lib/{TFM}/{name}.pdb", b"")
            check(f"{pid}: {name}.pdb is the PDB of {name}.dll", bool(dll) and bool(pdb) and dll_pdb_id(dll) == pdb_id(pdb))
            check(f"{pid}: {name}.pdb has SourceLink for the commit", source_link in pdb)

        smeta = nuspec(snupkg).find(f"{NS}metadata")
        ptype = smeta.find(f"{NS}packageTypes")
        check(f"{pid}: snupkg has the package type SymbolsPackage", ptype is not None and any(t.get("name") == "SymbolsPackage" for t in ptype))

    return 1 if failures else 0


if __name__ == "__main__":
    code = main()
    print("check_packages: " + ("failed" if code else "passed"))
    sys.exit(code)
