#!/usr/bin/env bash
# Pack the three packages and check them.
#
#   scripts/pack.sh           pack to artifacts/packages, then run scripts/check_packages.py
#   scripts/pack.sh --test    build Release, run the tests and the judge on it, and pack those same files.
#                             It needs Neo4j, as scripts/check.sh --test does. It can come before --smoke.
#   scripts/pack.sh --smoke   pack, then install the packages from that folder into a scratch copy
#                             of the quickstart server and into one scratch project for each README sample
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
export PATH="${DOTNET_ROOT:-$HOME/.dotnet}:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

step() { printf '\n== %s\n' "$1"; }

TEST=0; SMOKE=0
for arg in "$@"; do
  case "$arg" in
    --test) TEST=1 ;;
    --smoke) SMOKE=1 ;;
    *) echo "unknown option: $arg" >&2; exit 2 ;;
  esac
done

OUT="$ROOT/artifacts/packages"
# One build. The tests, the judge, and the packages use its files. The gate (scripts/check.sh) tests the Debug build.
step "build Release"
dotnet build Graphiti.Net.slnx -c Release --no-incremental --nologo -v quiet

if [ "$TEST" = 1 ]; then
  step "test Release"
  dotnet test --solution Graphiti.Net.slnx -c Release --no-build
  step "judge Release"
  # The runner names the Debug host. This call gives it the Release host and changes nothing else.
  python3 -B - <<'PY'
import sys
sys.path.insert(0, "port/judge")
import run
host = run.ROOT / "tests/Graphiti.Net.JudgeHost/bin/Release/net10.0/Graphiti.Net.JudgeHost.dll"
assert host.exists(), host
run.HOSTS["dotnet"] = ["dotnet", str(host)]
sys.argv = ["run.py", "--build", "dotnet", "--verbose"]
sys.exit(run.main())
PY
fi

step "pack"
rm -rf "$OUT"
mkdir -p "$OUT"
dotnet pack src/Graphiti.Net/Graphiti.Net.csproj -c Release --no-build -o "$OUT" --nologo -v quiet
dotnet pack src/Graphiti.Net.Neo4j/Graphiti.Net.Neo4j.csproj -c Release --no-build -o "$OUT" --nologo -v quiet
dotnet pack src/Graphiti.Net.SqlServer/Graphiti.Net.SqlServer.csproj -c Release --no-build -o "$OUT" --nologo -v quiet

step "check the packages"
python3 scripts/check_packages.py "$OUT"

if [ "$TEST" = 1 ]; then
  step "the packages hold the tested files"
  python3 - "$OUT" <<'PY'
import sys, zipfile
from pathlib import Path
bad = 0
for package in sorted(Path(sys.argv[1]).glob("*.nupkg")):
    with zipfile.ZipFile(package) as z:
        for name in z.namelist():
            if name.endswith(".dll"):
                dll = name.rsplit("/", 1)[1]
                if dll == "Graphiti.Net.SqlServer.dll":
                    # The gate has no SQL Server, so no test of the solution runs this file (debt T37). The check
                    # is that the package holds the file of this build, which the validation host also holds.
                    host = Path("tests/Graphiti.Net.SqlServer.Validation/bin/Release/net10.0", dll)
                    ok = host.read_bytes() == z.read(name)
                    bad += not ok
                    print(f"{'ok  ' if ok else 'FAIL'} {package.name}: {dll} is the file of this build. No test of the gate ran it.")
                    continue
                tested = [Path("tests", p, "bin/Release/net10.0", dll) for p in ("Graphiti.Net.E2E.Tests", "Graphiti.Net.JudgeHost", "Port.Evaluation")]
                ok = all(t.read_bytes() == z.read(name) for t in tested)
                bad += not ok
                print(f"{'ok  ' if ok else 'FAIL'} {package.name}: {dll} is the file that the tests and the judge ran")
sys.exit(1 if bad else 0)
PY
fi

if [ "$SMOKE" = 1 ]; then
  VERSION="$(dotnet msbuild Directory.Build.props -getProperty:Version | tr -d '[:space:]')"
  WORK="$(mktemp -d "${TMPDIR:-/tmp}/graphiti-smoke.XXXXXX")"
  trap 'rm -rf "$WORK"' EXIT
  export NUGET_PACKAGES="$WORK/nuget-packages"

  # The local feed holds the three packages. Graphiti.Net* comes from the local feed only.
  cat > "$WORK/nuget.config" <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$OUT" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Graphiti.Net*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML

  step "smoke: the quickstart server from the packages"
  APP="$WORK/Quickstart.Server"
  mkdir -p "$APP"
  tar -C examples/Quickstart/Quickstart.Server --exclude=./bin --exclude=./obj -cf - . | tar -C "$APP" -xf -
  cp Directory.Build.props "$WORK/Directory.Build.props"
  # The central package versions of the repository, plus the three packages.
  sed "s|</ItemGroup>|    <PackageVersion Include=\"Graphiti.Net\" Version=\"$VERSION\" />\n    <PackageVersion Include=\"Graphiti.Net.Neo4j\" Version=\"$VERSION\" />\n    <PackageVersion Include=\"Graphiti.Net.SqlServer\" Version=\"$VERSION\" />\n  </ItemGroup>|" Directory.Packages.props > "$WORK/Directory.Packages.props"
  python3 - "$APP/Quickstart.Server.csproj" <<'PY'
import re, sys
p = sys.argv[1]
s = open(p, encoding="utf-8").read()
s = re.sub(r'\s*<!--[^>]*?(?:PyCompat|carries this assembly)[^>]*?-->', '', s, flags=re.S)
s = re.sub(r'\s*<ProjectReference Include="[^"]*PyCompat[^"]*" />', '', s)
s = re.sub(r'<ProjectReference Include="[^"]*Graphiti\.Net\.csproj" />', '<PackageReference Include="Graphiti.Net" />', s)
s = re.sub(r'<ProjectReference Include="[^"]*Graphiti\.Net\.Neo4j\.csproj" />', '<PackageReference Include="Graphiti.Net.Neo4j" />', s)
s = re.sub(r'<ProjectReference Include="[^"]*Graphiti\.Net\.SqlServer\.csproj" />', '<PackageReference Include="Graphiti.Net.SqlServer" />', s)
assert "ProjectReference" not in s, s
open(p, "w", encoding="utf-8").write(s)
PY
  dotnet build "$APP/Quickstart.Server.csproj" -c Release -o "$WORK/app-out" --nologo -v quiet --configfile "$WORK/nuget.config"
  python3 - "$WORK/app-out" "$OUT" "$VERSION" <<'PY'
import sys, zipfile
from pathlib import Path
out, feed, version = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3]
sources = {
    "Graphiti.Net.dll": "Graphiti.Net",
    "Graphiti.Net.PyCompat.dll": "Graphiti.Net",
    "Graphiti.Net.Neo4j.dll": "Graphiti.Net.Neo4j",
    "Graphiti.Net.SqlServer.dll": "Graphiti.Net.SqlServer",
}
bad = 0
for dll, package in sources.items():
    with zipfile.ZipFile(feed / f"{package}.{version}.nupkg") as z:
        inner = z.read(f"lib/net10.0/{dll}")
    built = out / dll
    ok = built.exists() and built.read_bytes() == inner
    bad += 0 if ok else 1
    print(f"{'ok  ' if ok else 'FAIL'} smoke: {dll} in the build output equals the one in {package}")
deps = (out / "Quickstart.Server.deps.json").read_text()
for dll in sources:
    name = dll[:-4]
    has = name in deps
    bad += 0 if has else 1
    print(f"{'ok  ' if has else 'FAIL'} smoke: deps.json names {name}")
sys.exit(1 if bad else 0)
PY

  step "smoke: the sample of each README"
  # The samples sit in their own folder with an empty Directory.Build.props, so no setting of the repository reaches them.
  mkdir -p "$WORK/samples"
  echo '<Project />' > "$WORK/samples/Directory.Build.props"
  for pair in "src/Graphiti.Net/README.md:Core" "src/Graphiti.Net.Neo4j/README.md:Neo4j" "src/Graphiti.Net.SqlServer/README.md:SqlServer"; do
    readme="${pair%%:*}"; label="${pair##*:}"
    dir="$WORK/samples/Sample$label"
    mkdir -p "$dir"
    python3 - "$readme" "$dir/Program.cs" <<'PY'
import re, sys
text = open(sys.argv[1], encoding="utf-8").read()
blocks = re.findall(r"```csharp\n(.*?)```", text, re.S)
assert len(blocks) == 1, f"expected one csharp block, found {len(blocks)}"
open(sys.argv[2], "w", encoding="utf-8").write(blocks[0])
PY
    cat > "$dir/Sample$label.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
    <!-- The sample defines local functions and never calls them. -->
    <NoWarn>\$(NoWarn);CS8321</NoWarn>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Graphiti.Net$([ "$label" = Core ] || echo ".$label")" Version="$VERSION" />
  </ItemGroup>
</Project>
XML
    dotnet build "$dir/Sample$label.csproj" -c Release --nologo -v quiet --configfile "$WORK/nuget.config"
    echo "ok   smoke: the sample of $readme compiles"
  done
  printf '\nsmoke: passed\n'
fi

printf '\npack: passed\n'
