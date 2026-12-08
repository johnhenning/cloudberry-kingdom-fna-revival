"""Prepare a separate local checkout of the game for the .NET 10 desktop preview."""

import argparse
from pathlib import Path
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]
PATCHES = (
    "Resources.patch", "Tools.patch", "EzSong.patch", "Video.patch",
    "CloudberryKingdom.patch", "XnaGameClass.patch", "ParticleEmitter.patch",
    "DesktopPreview.patch",
)


def prepare(game: Path):
    if not (game / "Game/MainClass/CloudberryKingdom.cs").is_file():
        raise ValueError(f"Expected a local checkout of Pwnee Studios' game at {game}")
    if game == ROOT or ROOT in game.parents or game in ROOT.parents:
        raise ValueError("Use a game checkout outside the Revival checkout.")

    apply = [
        "git", "-C", game, "apply", "--ignore-space-change", "--whitespace=nowarn",
    ]
    patches = [ROOT / "patches" / name for name in PATCHES]
    files = {
        ROOT / "patches/Game.Core.csproj": game / "Game/Game.Core.csproj",
        ROOT / "desktop/Game.DesktopPreview.props": game / "Game/Game.DesktopPreview.props",
        ROOT / "desktop/OnlineLobbyMenu.cs": game / "Game/Menus/TitleScreen/OnlineLobbyMenu.cs",
        ROOT / "global.json": game / "global.json",
    }
    for project in ("Online", "LobbyServer"):
        for source in (ROOT / project).iterdir():
            if source.suffix in (".cs", ".csproj"):
                files[source] = game / project / source.name
    for source in (ROOT / "build").iterdir():
        if source.is_file():
            files[source] = game / "build" / source.name

    payloads = {}
    for source, destination in files.items():
        data = source.read_bytes()
        if source.suffix == ".cmd":
            data = data.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")
        if destination.exists() and destination.read_bytes() != data:
            raise ValueError(f"{destination} already exists with different contents. Use a fresh game checkout.")
        payloads[destination] = data

    subprocess.run([*apply, "--check", *patches], check=True)
    subprocess.run([*apply, *patches], check=True)
    for destination, data in payloads.items():
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(data)
    print(f"Prepared the .NET 10 desktop preview in {game}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_repo", type=Path, help="Local checkout of Pwnee Studios/Cloudberry-Kingdom")
    args = parser.parse_args()
    try:
        prepare(args.game_repo.resolve())
    except subprocess.CalledProcessError:
        sys.exit("The patches did not apply. Use a fresh checkout of the game revision listed in the README.")
    except (OSError, ValueError) as error:
        sys.exit(str(error))


if __name__ == "__main__":
    main()
