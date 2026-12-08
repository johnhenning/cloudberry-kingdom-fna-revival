import argparse
import hashlib
from pathlib import Path
import plistlib
import shutil
import stat
import subprocess
import sys
import tempfile
from urllib.request import urlopen
from zipfile import ZIP_DEFLATED, ZIP_STORED, ZipFile, ZipInfo


ROOT = Path(__file__).resolve().parents[1]
APP_NAME = "Cloudberry Kingdom.app"
FNA_ARCHIVE_URL = (
    "https://nightly.link/FNA-XNA/fnalibs-dailies/actions/artifacts/15351605366.zip"
)
FNA_ARCHIVE_SHA256 = "eba1cad5b78f55aba344a170e32dc24c7d257bf153d34b782552e7f4c1a24e34"
NATIVE_LIBRARIES = (
    "libSDL3.0.dylib",
    "libFNA3D.0.dylib",
    "libFAudio.0.dylib",
    "libtheorafile.dylib",
)
JOIN_LAUNCHER = """#!/bin/bash
set -e
cd -- "$(dirname -- "$0")"
printf 'Enter the Windows host IP or URL (for example 192.168.1.50 or http://192.168.1.50:5050): '
IFS= read -r lobby_url
if [ -z "$lobby_url" ]; then exit 0; fi
export CLOUDBERRY_LOBBY_URL="$lobby_url"
exec "./Cloudberry Kingdom.app/Contents/MacOS/CloudberryKingdom"
"""


def run(*command):
    subprocess.run(command, cwd=ROOT, check=True)


def install_native_libraries(destination, archive):
    with archive.open("rb") as source:
        digest = hashlib.file_digest(source, "sha256").hexdigest()
    if digest != FNA_ARCHIVE_SHA256:
        raise RuntimeError(f"FNA Apple archive checksum mismatch: {archive}")

    with ZipFile(archive) as native:
        for name in NATIVE_LIBRARIES:
            with native.open(f"osx/{name}") as source, (destination / name).open("wb") as target:
                shutil.copyfileobj(source, target)


def write_bundle_metadata(contents):
    with (contents / "Info.plist").open("wb") as manifest:
        plistlib.dump(
            {
                "CFBundleDevelopmentRegion": "en",
                "CFBundleDisplayName": "Cloudberry Kingdom",
                "CFBundleExecutable": "CloudberryKingdom",
                "CFBundleIdentifier": "local.cloudberrykingdom.lobbypreview",
                "CFBundleName": "Cloudberry Kingdom",
                "CFBundlePackageType": "APPL",
                "CFBundleShortVersionString": "0.1.0",
                "CFBundleVersion": "1",
                "LSMinimumSystemVersion": "14.0",
                "NSHighResolutionCapable": True,
                "NSLocalNetworkUsageDescription": "Connect to your Cloudberry Kingdom lobby server on the local network.",
            },
            manifest,
        )


def write_zip(folder, archive):
    with ZipFile(archive, "w", compression=ZIP_DEFLATED, compresslevel=6) as package:
        for path in sorted(folder.rglob("*")):
            name = path.relative_to(folder).as_posix()
            if path.is_symlink():
                link = ZipInfo(name)
                link.create_system = 3
                link.external_attr = (stat.S_IFLNK | 0o777) << 16
                package.writestr(link, str(path.readlink()))
            elif path.is_file():
                compression = ZIP_STORED if path.suffix in {".ogg", ".ogv"} else ZIP_DEFLATED
                package.write(path, name, compress_type=compression)


def build(args):
    game = args.game_repo.resolve()
    project = game / "Game" / "Game.Core.csproj"
    if not (project.parent / "Game.DesktopPreview.props").is_file():
        raise RuntimeError("Run apply_desktop_preview.py on your local game checkout first.")

    source = args.content.resolve()
    required = ("White.xnb", "Shaders/BasicEffect.fxb", "Objects/TigarBob.smo")
    if any(not (source / file).is_file() for file in required):
        raise RuntimeError("--content must point to the compiled Content folder from a desktop build.")
    destination = args.output.resolve()
    if destination.exists():
        raise RuntimeError(f"Choose a new output path. {destination} already exists.")
    destination.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="ck-macos-", dir=destination.parent) as temporary:
        work = Path(temporary)
        archive = args.native_zip.resolve() if args.native_zip else work / "fnalibs-apple.zip"
        if not args.native_zip:
            with urlopen(FNA_ARCHIVE_URL, timeout=60) as source_zip, archive.open("wb") as target:
                shutil.copyfileobj(source_zip, target)

        folder = work / "package"
        bundle = folder / APP_NAME
        contents = bundle / "Contents"
        executable_dir = contents / "MacOS"
        resources = contents / "Resources"
        executable_dir.mkdir(parents=True)
        resources.mkdir()
        run(
            "dotnet", "publish", project,
            "-m:1", "-c", "Release", "-r", f"osx-{args.arch}", "--self-contained", "true",
            "-p:PublishTrimmed=false", "-o", executable_dir,
        )
        install_native_libraries(executable_dir, archive)
        # The apphost resolves its managed entry point and runtime from the same directory.
        # Keep native code in MacOS and managed resources in Resources for bundle signing.
        for file in executable_dir.iterdir():
            if file.name == "CloudberryKingdom":
                continue
            if file.suffix == ".dylib":
                (resources / file.name).symlink_to(Path("../MacOS") / file.name)
            else:
                file.rename(resources / file.name)
                file.symlink_to(Path("../Resources") / file.name)
        shutil.copytree(source, resources / "Content")
        fna_licenses = game.parent / "FNA" / "licenses"
        shutil.copytree(fna_licenses, resources / "FNA-Licenses")
        shutil.copy2(ROOT / "LICENSE", resources / "FNA-Revival-LICENSE")
        shutil.copy2(ROOT / "NOTICE.md", resources / "FNA-Revival-NOTICE.md")
        (executable_dir / "Content").symlink_to("../Resources/Content", target_is_directory=True)
        write_bundle_metadata(contents)

        run(args.install_name_tool, "-add_rpath", "@executable_path", executable_dir / "CloudberryKingdom")
        if args.rcodesign:
            run(args.rcodesign.resolve(), "sign", bundle)
        else:
            for library in executable_dir.glob("*.dylib"):
                run("codesign", "--force", "--sign", "-", library)
            run("codesign", "--force", "--sign", "-", bundle)
            run("codesign", "--verify", "--deep", "--strict", bundle)

        launcher = folder / "Join Windows Lobby.command"
        launcher.write_text(JOIN_LAUNCHER, encoding="utf-8")
        launcher.chmod(0o755)
        (folder / "README.txt").write_text(
            "Cloudberry Kingdom — macOS lobby preview\n\n"
            "Open Cloudberry Kingdom.app for local play. To join a Windows-hosted\n"
            "lobby, start the lobby server on the Windows PC's LAN address and open\n"
            "Join Windows Lobby.command on the Mac. Enter the server URL, then open\n"
            "Online Co-op in the game to join by code or browse public lobbies.\n\n"
            "The build is ad-hoc signed and includes the .NET runtime. The lobby\n"
            "preview ends at the ready roster. Networked levels are pending.\n",
            encoding="utf-8",
        )
        staged_zip = work / destination.name
        write_zip(folder, staged_zip)
        staged_zip.replace(destination)
    print(f"macOS preview ready: {destination}")


def main():
    parser = argparse.ArgumentParser(description="Package a local macOS lobby preview.")
    parser.add_argument("--game-repo", type=Path, required=True)
    parser.add_argument("--arch", choices=("arm64", "x64"), default="arm64")
    parser.add_argument("--content", type=Path, required=True)
    parser.add_argument("--native-zip", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--install-name-tool", default="install_name_tool")
    parser.add_argument("--rcodesign", type=Path, help="Cross-host ad-hoc signer")
    args = parser.parse_args()
    if sys.platform != "darwin" and not args.rcodesign:
        parser.error("Cross-host builds require --install-name-tool and --rcodesign.")
    build(args)


if __name__ == "__main__":
    main()
