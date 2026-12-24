"""Build a Filee Rust installer for the upstream version checked out in upstream/.

Steps (each one stops the build with a message when it fails):
  1. patch   upstream/ is at a tag and patches/hosted.patch is applied (3-way; a conflict stops here)
  2. fonts   upstream's embedded fonts (fetch_upstream_fonts.py: parsed from its build script, SHA-256 checked)
  3. dotnet  publish the patched Filee.App (self-contained, ReadyToRun) → build/upstream-publish
  4. base    the official win-Portable.zip of that tag (SHA256SUMS checked) → cache/upstream-releases/<tag>
  5. stage   build/stage: portable + patched Filee.dll and Filee.Engines.dll (+pdb/xml), i18n, icon, licenses, README.txt
  6. cargo   shell/ release build → build/stage/filee-rust.exe (cargo test first)
  7. check   filee-cli version, filee-rust --selftest, one real conversion with the staged CLI
  8. setup   installer/ (our fork of upstream's Filee.Setup) published as one trimmed file, the stage packed into it by
             installer/tools/make-setup.cs → dist/FileeRust-<ver>-Setup.exe

Usage: python build_release.py [--version 1.10] [--skip-tests] [--setup-only]
Version: Filee Rust's own major.minor (VERSION below; 2026-10-29: 「版本號我想改v1.9」). Up to rust.9 it was
<upstream version>-rust.<N>; installed copies of those still update (工具/publish.py, LEGACY_VERSION).
Raise VERSION (1.9 → 1.10 → …) whenever a changed build goes to other computers, so its installer has a new name and
installed copies see it as newer.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VERSION = "1.11"  # 2026-12-25: the settings window updates Filee Rust, not the original Filee
# Before: 1.10 upstream 2.8.0; 1.9 own version numbers, a PDF donut the user arranged gets no new groups; 2.2.0-rust.9 PDF toolbox name, update notices; 8 PDF merge / split group; 7 installer is our fork of upstream's
# Avalonia Setup; 6 save-race crash fix and bug sweep; 5 self-update; 4 renamed to Filee Rust; 3 PDF Office group;
# 2 empty-donut fix.
UPSTREAM = ROOT / "upstream"
PUBLIC_KEY = ROOT / "packaging" / "update.pub"
PATCH = ROOT / "patches" / "hosted.patch"
BUILD = ROOT / "build"
STAGE = BUILD / "stage"
PUBLISH = BUILD / "upstream-publish"
CACHE = ROOT / "cache" / "upstream-releases"
DIST = ROOT / "dist"
SHELL = ROOT / "shell"
PY = sys.executable
DOTNET = Path(r"C:\Program Files\dotnet\dotnet.exe")
INSTALLER = ROOT / "installer"
SETUP_PUBLISH = BUILD / "setup-publish"
REPO = "KnifeLemon/Filee"


class Fail(Exception):
    pass


def step(name: str) -> None:
    print(f"\n=== {name}", flush=True)


def run(cmd: list, cwd: Path | None = None, env: dict | None = None, quiet: bool = False) -> str:
    out = subprocess.run(cmd, cwd=cwd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if out.returncode != 0:
        tail = "\n".join((out.stdout + out.stderr).strip().splitlines()[-30:])
        raise Fail(f"{' '.join(map(str, cmd))} → exit {out.returncode}\n{tail}")
    if not quiet and out.stdout.strip():
        print("\n".join(out.stdout.strip().splitlines()[-8:]))
    return out.stdout


def cli_env() -> dict:
    """For every filee-cli run of the build: an empty data folder. The CLI upgrades the settings it finds, and the user's
    own (%APPDATA%\\Filee) must not be upgraded before the Filee Rust installed here is (2026-12-25: it was)."""
    folder = BUILD / "cli-data"
    folder.mkdir(parents=True, exist_ok=True)
    return dict(os.environ, FILEE_DATA_DIR=str(folder))


def git(*args: str, quiet: bool = True) -> str:
    return run(["git", "-C", str(UPSTREAM), *args], quiet=quiet)


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def upstream_tag() -> str:
    tag = git("describe", "--tags", "--exact-match", "HEAD").strip()
    if not tag.startswith("v"):
        raise Fail(f"upstream/ HEAD is not at a release tag ({tag})")
    return tag


def ensure_patch() -> None:
    """Applied already (reverse check passes) → nothing to do; else apply 3-way."""
    probe = subprocess.run(["git", "-C", str(UPSTREAM), "apply", "--reverse", "--check", str(PATCH)],
                           capture_output=True)
    if probe.returncode == 0:
        print("hosted.patch is applied")
        return
    res = subprocess.run(["git", "-C", str(UPSTREAM), "apply", "--3way", str(PATCH)],
                         capture_output=True, text=True, encoding="utf-8", errors="replace")
    git("reset", "-q")  # --3way stages it too; keep it in the working tree only (update.py takes it off from there)
    if res.returncode != 0:
        raise Fail("hosted.patch does not apply to this upstream version; resolve the conflict in upstream/, then\n"
                   "  python 工具/update.py --save-patch\n" + res.stdout + res.stderr)
    print("hosted.patch applied")


def check_schema() -> None:
    """shell/ only writes data files of the settings schema it knows: a new upstream schema has to be raised there."""
    theirs = re.search(r"CurrentSchemaVersion = (\d+)",
                       (UPSTREAM / "src/Filee.Core/Settings/AppSettings.cs").read_text(encoding="utf-8"))
    ours = re.search(r"SCHEMA_VERSION: i64 = (\d+)", (SHELL / "src/core/store.rs").read_text(encoding="utf-8"))
    if not theirs or not ours or theirs[1] != ours[1]:
        raise Fail(f"settings schema: upstream {theirs and theirs[1]}, shell/src/core/store.rs {ours and ours[1]}; read "
                   "upstream's SettingsMigrations for what changed, then raise SCHEMA_VERSION")
    print(f"settings schema {ours[1]}")


def download(url: str, target: Path) -> None:
    tmp = target.with_suffix(target.suffix + ".part")
    with urllib.request.urlopen(url, timeout=120) as r, tmp.open("wb") as f:
        shutil.copyfileobj(r, f, 1 << 20)
    tmp.replace(target)


def portable_base(tag: str) -> Path:
    version = tag[1:]
    folder = CACHE / tag
    folder.mkdir(parents=True, exist_ok=True)
    sums = folder / f"Filee-{version}-SHA256SUMS.txt"
    zip_path = folder / f"Filee-{version}-win-Portable.zip"
    base = f"https://github.com/{REPO}/releases/download/{tag}"
    if not sums.exists():
        download(f"{base}/{sums.name}", sums)
    expected = next((line.split()[0].lower() for line in sums.read_text(encoding="utf-8").splitlines()
                     if line.strip().endswith(zip_path.name)), None)
    if not expected:
        raise Fail(f"{sums.name} has no line for {zip_path.name}")
    if not zip_path.exists() or sha256(zip_path) != expected:
        print(f"downloading {zip_path.name} (GitHub is slow on this machine; ~150 MB)")
        download(f"{base}/{zip_path.name}", zip_path)
        if sha256(zip_path) != expected:
            zip_path.unlink()
            raise Fail(f"{zip_path.name}: SHA-256 does not match SHA256SUMS")
    print(f"{zip_path.name} verified")
    extracted = folder / "portable"
    if not (extracted / "filee-cli.exe").exists():
        if extracted.exists():
            shutil.rmtree(extracted)
        with zipfile.ZipFile(zip_path) as z:
            z.extractall(extracted)
        # The zip may hold one top folder.
        inner = [p for p in extracted.iterdir()]
        if len(inner) == 1 and inner[0].is_dir() and (inner[0] / "filee-cli.exe").exists():
            for p in inner[0].iterdir():
                p.rename(extracted / p.name)
            inner[0].rmdir()
    # Since 2.5 the official Portable carries this marker (PortableMode.MarkerName): with it Filee keeps its data in
    # app\data, not in %APPDATA%\Filee, where filee-rust.exe and the user's own settings are. Taken off here, before
    # step 4 runs this filee-cli (which would leave a data folder behind that then ships in the installer).
    (extracted / "filee.portable").unlink(missing_ok=True)
    shutil.rmtree(extracted / "data", ignore_errors=True)
    return extracted


def local_path_leaks(folder: Path, suffixes: tuple = ()) -> list[str]:
    """Files under `folder` (only those ending in `suffixes`, when given) naming this project's folder or the user's
    profile (UTF-8 or UTF-16): the installer goes to other computers and to public releases."""
    needles = {str(ROOT), str(Path.home())}
    needles = [n.encode(enc) for n in needles for enc in ("utf-8", "utf-16-le")]
    found = []
    for p in folder.rglob("*"):
        if p.is_file() and (not suffixes or p.suffix.lower() in suffixes) and p.stat().st_size < 300_000_000:
            data = p.read_bytes()
            if any(n in data for n in needles):
                found.append(str(p.relative_to(folder)))
    return found


def stage(tag: str, portable: Path, exe: Path, app_ver: str) -> None:
    if STAGE.exists():
        shutil.rmtree(STAGE)
    shutil.copytree(portable, STAGE / "app")
    # Patched: Filee.dll (hosted mode, weekly engine update), Filee.Core.dll (saving waits out a file someone has
    # open) and Filee.Engines.dll (Microsoft Office engine, 7-Zip MSI); filee-cli.exe loads the last two from the
    # same folder. Every project the patch touches must be listed here, or the official DLL ships without the fix.
    patched = ("Filee.dll", "Filee.pdb", "Filee.xml", "Filee.Core.dll", "Filee.Core.pdb", "Filee.Core.xml",
               "Filee.Engines.dll", "Filee.Engines.pdb", "Filee.Engines.xml")
    for project in sorted(set(re.findall(r"^diff --git a/src/([^/]+)/", PATCH.read_text(encoding="utf-8"), re.M))):
        dll = "Filee.dll" if project == "Filee.App" else f"{project}.dll"
        if dll not in patched:
            raise Fail(f"the patch changes {project} but {dll} is not copied from our build")
    for name in patched:
        if (PUBLISH / name).exists():
            shutil.copy2(PUBLISH / name, STAGE / "app" / name)
        elif name.endswith(".pdb"):
            # Ours is embedded in the DLL (see "3 dotnet publish"); the official one would not match it.
            (STAGE / "app" / name).unlink(missing_ok=True)
        else:
            raise Fail(f"{name} missing from the publish folder")
    # The patched DLL must carry the fonts (39 MB); ours is a little larger than the official one (embedded PDB).
    official = (portable / "Filee.dll").stat().st_size
    ours = (STAGE / "app" / "Filee.dll").stat().st_size
    if ours < official - 5_000_000:
        raise Fail(f"patched Filee.dll is {ours:,} bytes, official {official:,}: fonts or resources missing?")
    shutil.copytree(UPSTREAM / "src" / "Filee.App" / "Assets" / "i18n", STAGE / "i18n")
    shutil.copy2(UPSTREAM / "src" / "Filee.App" / "Assets" / "Icons" / "filee.ico", STAGE / "filee.ico")
    licenses = STAGE / "licenses"
    licenses.mkdir()
    shutil.copy2(UPSTREAM / "LICENSE", licenses / "Filee-LICENSE.txt")
    shutil.copy2(UPSTREAM / "THIRD-PARTY-NOTICES.md", licenses / "Filee-THIRD-PARTY-NOTICES.md")
    shutil.copy2(ROOT / "LICENSE", licenses / "FileeRust-LICENSE.txt")
    shutil.copy2(PATCH, licenses / "hosted.patch")
    shutil.copy2(exe, STAGE / "filee-rust.exe")
    # Self-update (core::self_update): this build's version, and the public key releases must be signed with.
    (STAGE / "version.txt").write_text(app_ver + "\n", encoding="utf-8")
    if PUBLIC_KEY.exists():
        shutil.copy2(PUBLIC_KEY, STAGE / "update.pub")
    else:
        print("note: no packaging/update.pub (uv run 工具/publish.py new-key): this build will not update itself")
    (STAGE / "README.txt").write_text(
        f"Filee Rust for Filee {tag}\r\n\r\n"
        "filee-rust.exe runs in the tray: Ctrl+drag files in Explorer for the donut, Ctrl+Alt+Space for the\r\n"
        "selected files, right-click > Convert with Filee. Settings and tools open upstream Filee on demand.\r\n"
        "Conversions run in app\\filee-cli.exe. Data: %APPDATA%\\Filee (shared with upstream Filee).\r\n"
        "Office documents go to Microsoft Office first when it converts on this PC, else to LibreOffice.\r\n"
        "Filee Rust updates itself from its GitHub releases (signed; tray > Check for updates; the tray menu shows\r\n"
        "this machine's id). Off: {\"autoUpdate\": false} in %LOCALAPPDATA%\\FileeLite\\lite.json.\r\n"
        "The downloaded engines and 7-Zip are updated weekly in the background (logs: %LOCALAPPDATA%\\FileeLite).\r\n\r\n"
        "Filee is MIT licensed by Filee contributors; app\\Filee.dll and app\\Filee.Engines.dll are built from its source with\r\n"
        "licenses\\hosted.patch applied. Third-party notices: licenses\\.\r\n",
        encoding="utf-8")


def build_setup(app_ver: str, env: dict) -> Path:
    """Publish installer/ (one self-contained, trimmed file) and pack the stage into it → dist/FileeRust-<ver>-Setup.exe.
    The Setup program must not carry this computer's paths either: PathMap, no PDB, and the intermediate (uncompressed)
    assemblies are scanned too, because the single-file bundle compresses what it holds."""
    shutil.rmtree(SETUP_PUBLISH, ignore_errors=True)
    for obj in (INSTALLER / "obj").glob("Release"):
        shutil.rmtree(obj, ignore_errors=True)  # a full compile: MSBuild doesn't count PathMap as an input
    run([str(DOTNET), "publish", str(INSTALLER / "FileeRust.Setup.csproj"), "-c", "Release", "-r", "win-x64",
         "-p:FileeSetupPublish=true", f"-p:Version={app_ver}", f"-p:PathMap={ROOT}=/_", "-p:DebugType=none",
         "-o", str(SETUP_PUBLISH), "-v:quiet", "-nologo"], env=env, quiet=True)
    program = SETUP_PUBLISH / "Filee.Setup.exe"
    if not program.exists():
        raise Fail("the installer was not published (installer/FileeRust.Setup.csproj)")
    print(f"Setup program {program.stat().st_size / 1e6:.1f} MB")
    leaks = local_path_leaks(SETUP_PUBLISH) + local_path_leaks(INSTALLER / "obj" / "Release", (".dll", ".exe"))
    if leaks:
        raise Fail("the Setup program names this computer's folders: " + ", ".join(sorted(set(leaks))[:5]))
    DIST.mkdir(exist_ok=True)
    setup = DIST / f"FileeRust-{app_ver}-Setup.exe"
    run([str(DOTNET), "run", str(INSTALLER / "tools" / "make-setup.cs"), "-c", "Release", "--",
         str(program), str(STAGE), app_ver, str(setup)], env=env, quiet=False)
    if not setup.exists():
        raise Fail(f"{setup.name} was not made")
    leaks = local_path_leaks_file(setup)
    if leaks:
        raise Fail(f"{setup.name} names this computer's folders")
    print("no local paths in the Setup program or its payload (the stage was checked above)")
    return setup


def local_path_leaks_file(path: Path) -> bool:
    """One file (the finished Setup) naming this project's folder or the user's profile."""
    data = path.read_bytes()
    needles = [n.encode(enc) for n in {str(ROOT), str(Path.home())} for enc in ("utf-8", "utf-16-le")]
    return any(n in data for n in needles)


def smoke(tag: str) -> None:
    cli = STAGE / "app" / "filee-cli.exe"
    portable = [n for n in ("filee.portable", "data") if (STAGE / "app" / n).exists()]
    if portable:
        raise Fail(f"the stage has app\\{portable[0]} (portable mode): Filee would not use %APPDATA%\\Filee")
    version = run([str(cli), "version"], quiet=True, env=cli_env()).strip()
    if tag[1:] not in version:
        raise Fail(f"staged filee-cli says '{version}', expected {tag}")
    print(f"filee-cli: {version}")
    report = run([str(STAGE / "filee-rust.exe"), "--selftest"], quiet=True, env=cli_env())
    print(report.strip())
    if not report.strip().endswith("PASS"):
        raise Fail("filee-rust --selftest failed")
    # One real conversion with the staged CLI, on a copy of the data (the user's own data is never written).
    work = BUILD / "smoke"
    if work.exists():
        shutil.rmtree(work)
    (work / "data").mkdir(parents=True)
    src = Path(os.environ.get("APPDATA", "")) / "Filee"
    for name in ("settings.json", "presets.json", "profiles.json"):
        if (src / name).exists():
            shutil.copy2(src / name, work / "data" / name)
    sample = work / "sample.svg"
    sample.write_text('<svg xmlns="http://www.w3.org/2000/svg" width="200" height="100">'
                      '<rect width="200" height="100" fill="#7F77DD"/></svg>', encoding="utf-8")
    env = dict(os.environ, FILEE_DATA_DIR=str(work / "data"))
    out = run([str(cli), "convert", str(sample), "--to", "png", "-o", str(work / "out"), "--json"], env=env, quiet=True)
    if not (work / "out" / "sample.png").exists():
        raise Fail("smoke conversion made no PNG:\n" + out[-800:])
    print("smoke conversion: ok (svg → png)")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--version", default=VERSION, help="Filee Rust's version, major.minor (default VERSION)")
    ap.add_argument("--skip-tests", action="store_true", help="skip cargo test (not for releases)")
    ap.add_argument("--setup-only", action="store_true",
                    help="only step 8, on the stage that is there (build/stage/version.txt names its version): for working on installer/")
    args = ap.parse_args()
    try:
        if args.setup_only:
            step("8 installer (stage as it is)")
            app_ver = (STAGE / "version.txt").read_text(encoding="utf-8").strip()
            env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
            setup = build_setup(app_ver, env)
            print(f"PASS: {setup} ({setup.stat().st_size / 1e6:.1f} MB)")
            return 0
        step("1 patch")
        tag = upstream_tag()
        ensure_patch()
        check_schema()
        if not re.fullmatch(r"\d+\.\d+(\.\d+)?", args.version):
            raise Fail(f"--version {args.version!r} is not major.minor (1.10) or major.minor.patch")
        app_ver = args.version

        step("2 fonts")
        run([PY, "-I", "-X", "utf8", str(ROOT / "工具" / "fetch_upstream_fonts.py")])

        step("3 dotnet publish")
        env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
        # A full compile every time: an incremental one keeps DLLs built before PathMap/DebugType applied (with this
        # computer's paths in them), since MSBuild doesn't count those properties as inputs.
        for obj in (UPSTREAM / "src").glob("*/obj/Release/net10.0/win-x64"):
            shutil.rmtree(obj, ignore_errors=True)
        run([str(DOTNET), "publish", str(UPSTREAM / "src" / "Filee.App" / "Filee.App.csproj"), "-c", "Release",
             "-r", "win-x64", "--self-contained", "-p:PublishReadyToRun=true", "-o", str(PUBLISH),
             # The DLLs and PDBs name their source and obj paths; without this they carry this computer's folder.
             f"-p:PathMap={UPSTREAM}=/_/upstream",
             # ReadyToRun writes the obj\…\Filee.pdb path into Filee.dll regardless; an embedded PDB has none (and
             # stack traces keep their line numbers).
             "-p:DebugType=embedded",
             "-v:quiet", "-nologo"], env=env, quiet=True)
        print(f"Filee.dll {(PUBLISH / 'Filee.dll').stat().st_size:,} bytes")

        step("4 official portable")
        portable = portable_base(tag)

        # The shell embeds this version's format table (core/formats_default.txt): regenerate it from the CLI.
        table = SHELL / "src" / "core" / "formats_default.txt"
        fresh = run([str(portable / "filee-cli.exe"), "formats"], quiet=True, env=cli_env()).replace("\r\n", "\n")
        if fresh.strip() and (not table.exists() or table.read_text(encoding="utf-8").replace("\r\n", "\n") != fresh):
            table.write_text(fresh, encoding="utf-8", newline="\n")
            print("formats_default.txt regenerated for", tag)

        step("6 cargo")  # before staging: the stage needs the exe
        # Panic locations name the crates' source folders (the cargo registry under the user's profile, this
        # project). CARGO_ENCODED_RUSTFLAGS because the project path has spaces; tests get the same flags so the
        # build is not done twice.
        sep = "\x1f"
        cargo_env = dict(os.environ, CARGO_ENCODED_RUSTFLAGS=sep.join([
            f"--remap-path-prefix={Path.home() / '.cargo'}=/cargo",
            f"--remap-path-prefix={ROOT}=/_",
        ]))
        if not args.skip_tests:
            run(["cargo", "test", "--release", "--quiet"], cwd=SHELL, quiet=True, env=cargo_env)
            print("cargo test: ok")
        run(["cargo", "build", "--release", "--quiet"], cwd=SHELL, quiet=True, env=cargo_env)
        exe = SHELL / "target" / "release" / "filee-rust.exe"

        step("5 stage")
        stage(tag, portable, exe, app_ver)
        print(f"staged {sum(1 for _ in STAGE.rglob('*') if _.is_file())} files")

        step("7 checks")
        smoke(tag)
        leaks = local_path_leaks(STAGE)
        if leaks:
            raise Fail("the stage names this computer's folders: " + ", ".join(leaks[:5]))
        print("no local paths in the stage")

        step("8 installer")
        setup = build_setup(app_ver, env)
        manifest = {"upstream": tag, "version": app_ver, "setup": setup.name,
                    "sha256": sha256(setup), "bytes": setup.stat().st_size}
        (DIST / f"FileeRust-{app_ver}.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        print(f"PASS: {setup} ({setup.stat().st_size / 1e6:.1f} MB)")
        return 0
    except Fail as e:
        print(f"FAIL: {e}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
