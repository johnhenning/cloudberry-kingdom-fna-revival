"""Prepare a separate local checkout of the game for the .NET 10 desktop preview."""

import argparse
from pathlib import Path
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]
FNA_MODULE = Path("deps/FNA")
GAME_MODULE = Path("deps/Cloudberry-Kingdom")
DESKTOP_WORKTREE = ROOT / "deps/desktop-game"
PATCHES = (
    "Resources.patch", "Tools.patch", "EzSong.patch", "Video.patch",
    "XnaGameClass.patch", "ParticleEmitter.patch",
    "DesktopPreview.patch", "DotnetCompatibility.patch", "ControllerPrompts.patch",
    "LobbyInputViewport.patch", "OnlineModes.patch",
)


def prepare_worktree():
    subprocess.run(
        ["git", "-C", ROOT, "submodule", "update", "--init", "--recursive", "--", FNA_MODULE, GAME_MODULE],
        check=True,
    )
    source = ROOT / GAME_MODULE
    if not DESKTOP_WORKTREE.exists():
        subprocess.run(
            ["git", "-C", source, "worktree", "add", "--detach", DESKTOP_WORKTREE],
            check=True,
        )
    else:
        def checkout(repo):
            return subprocess.check_output(
                ["git", "-C", repo, "rev-parse", "--path-format=absolute", "--git-common-dir", "HEAD"],
                text=True,
            ).splitlines()

        if not (DESKTOP_WORKTREE / ".git").is_file() or checkout(source) != checkout(DESKTOP_WORKTREE):
            raise ValueError(f"{DESKTOP_WORKTREE} is already in use. Move it before preparing a new desktop build.")
    return DESKTOP_WORKTREE


def prepare(game: Path):
    if not (game / "Game/MainClass/CloudberryKingdom.cs").is_file():
        raise ValueError(f"Expected a local checkout of Pwnee Studios' game at {game}")
    apply = [
        "git", "-C", game, "apply", "--ignore-space-change", "--whitespace=nowarn",
    ]
    patches = [ROOT / "patches" / name for name in PATCHES]
    files = {
        ROOT / "patches/Game.Core.csproj": game / "Game/Game.Core.csproj",
        ROOT / "desktop/Game.DesktopPreview.props": game / "Game/Game.DesktopPreview.props",
        ROOT / "desktop/OnlineLobbyMenu.cs": game / "Game/Menus/TitleScreen/OnlineLobbyMenu.cs",
        ROOT / "desktop/OnlineMatch.cs": game / "Game/Menus/TitleScreen/OnlineMatch.cs",
        ROOT / "desktop/ControllerPrompts.cs": game / "Game/Engine/Input/ControllerPrompts.cs",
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

    already_applied = subprocess.run(
        [*apply, "--reverse", "--check", *reversed(patches)],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    ).returncode == 0
    if not already_applied:
        subprocess.run([*apply, "--check", *patches], check=True)
        subprocess.run([*apply, *patches], check=True)
    for destination, data in payloads.items():
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(data)
    print(f"Prepared the .NET 10 desktop preview in {game}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "game_repo", nargs="?", type=Path,
        help="Existing game checkout outside Revival. Defaults to a worktree made from the pinned submodules.",
    )
    args = parser.parse_args()
    try:
        if args.game_repo is None:
            game = prepare_worktree()
        else:
            game = args.game_repo.resolve()
            if game == ROOT or ROOT in game.parents or game in ROOT.parents:
                raise ValueError("For an explicit game path, use a checkout outside the Revival repository.")
        prepare(game)
    except subprocess.CalledProcessError:
        sys.exit("Desktop preview setup failed. See the Git error above and the setup steps in the README.")
    except (OSError, ValueError) as error:
        sys.exit(str(error))


if __name__ == "__main__":
    main()
