# Cloudberry Kingdom — FNA Revival

Build tooling and source patches that revive **Cloudberry Kingdom** (Pwnee Studios, 2013)
on **Windows, macOS, and Linux** via [FNA](https://fna-xna.github.io/), and on the
**Anbernic R36S** handheld (ArkOS) via the PortMaster FNA-on-Mono runtime.

The original game runs on the long-dead **XNA Framework**, so it won't build or run on a
modern machine as-is. This project migrates it to FNA (an actively-maintained,
cross-platform XNA4 reimplementation) and rebuilds all of its content with an open toolchain.

> Revival tracks build tooling, patches, original extension code, documentation, and Git
> submodule pointers. The game source and assets come directly from Pwnee Studios' repository
> and are used in your local build. See [Legal / "Bring Your Own Source"](#legal--bring-your-own-source).

---

## Build targets

| Target | Output | Verification |
|---|---|---|
| Windows x64 | Self-contained .NET 10 game and lobby server, with windowed and fullscreen launchers | Cross-built and package contents verified. Windows 11 launch pending. |
| macOS Apple Silicon | Self-contained, ad-hoc signed .NET 10 app bundle in a ZIP | Cross-built, with bundle contents and code signatures verified. Native launch pending. |
| macOS Intel | The same local packager targets `osx-x64` with `--arch x64` | Packaging option available. Native verification pending. |
| Linux x64 | Self-contained .NET 10 executable assembled with compiled content and FNA native libraries | Headless game smoke test passed, including fullscreen, lobby navigation, and SDL virtual controller prompts. |
| R36S / ArkOS | PortMaster package using Mono, SDL2, and GLES | See the original [R36S build guide](docs/R36S.md). |

The desktop preview includes .NET in its output. Install the SDK on the
machine that builds it. See [TECHNICAL.md](docs/TECHNICAL.md) for the original
Revival build and porting details.

## .NET 10 desktop preview

### Prepare the desktop source

Use Git, Python 3.11 or newer, and the .NET 10 SDK. The Git submodules pin the game's
[`2223d1c` revision](https://github.com/PwneeStudios/Cloudberry-Kingdom/tree/2223d1ce996567c2efbd2a35b400287e25f2e215)
and [FNA 26.12](https://github.com/FNA-XNA/FNA/tree/26.12).

From a Git checkout of Revival, prepare the preview.

```bash
python3 scripts/apply_desktop_preview.py
```

On Windows, run `py -3 scripts/apply_desktop_preview.py`. The script initializes
both submodules, including FNA's dependencies, and applies the patches in the
ignored `deps/desktop-game` worktree. If you already have the game and FNA
cloned as sibling directories, pass your clean game checkout as the script's
argument.

### Build on Windows

Install PowerShell 7, the Windows SDK, FFmpeg, and the MonoGame Content Builder.
Extract the pinned [FNA native library archive](https://nightly.link/FNA-XNA/fnalibs-dailies/actions/artifacts/16034056229.zip)
into `deps/desktop-game/build/fnalibs/`, then run the release script.

```powershell
Set-Location deps/desktop-game
pwsh build/build_release.ps1
```

The build writes compiled assets to `Game/BuiltContent` and the playable
build to `dist/CloudberryKingdom` inside the worktree. Use
`pwsh build/build_release.ps1 -SkipContent` to reuse existing compiled assets.
Open `Start-CloudberryKingdom.cmd` for a windowed launch with startup logs,
or `Start-CloudberryKingdom-Fullscreen.cmd` for fullscreen. You can also
change fullscreen in the game's Options menu. On ultrawide displays, the
game keeps a centered 16:9 play area with side bars.

### Build on macOS

Install the Xcode Command Line Tools, prepare the desktop source, and copy
`Game/BuiltContent` from your local Windows build. From the Revival checkout,
point the packager at that folder.

```bash
python3 scripts/build-macos.py --game-repo deps/desktop-game \
  --content /path/to/BuiltContent --output CloudberryKingdom-mac-arm64.zip
```

For an Intel build, pass `--arch x64` and use an output name ending in
`mac-x64.zip`. Extract the ZIP and open **Cloudberry Kingdom.app**. The Mac
build uses the system pointer in menus.

### Build on Linux x64

Prepare the desktop source. Copy `Game/BuiltContent` from your local Windows
build and extract the pinned FNA archive linked above. From the Revival
checkout, publish the game and add the Linux native libraries and content.

```bash
dotnet publish deps/desktop-game/Game/Game.Core.csproj -c Release \
  -r linux-x64 --self-contained true -p:PublishTrimmed=false -o dist/linux-x64
cp /path/to/fnalibs/lib64/{libSDL3.so.0,libFNA3D.so.0,libFAudio.so.0,libtheorafile.so} dist/linux-x64/
mkdir -p dist/linux-x64/Content
cp -R /path/to/BuiltContent/. dist/linux-x64/Content/
./dist/linux-x64/CloudberryKingdom --safe-window
```

### Test controllers and LAN co-op

The preview shows Xbox, PlayStation, or Nintendo Switch prompts for the
active controller. The bottom face button displays **B** on Switch Pro.
In **Join by Code**, use the D-pad to cycle characters, the confirm button
to add a character, and Start to join.

On Windows, run `Start-Lobby-Server.cmd` for a same-PC test. For a Windows
host and a second device on the LAN, run the following in PowerShell from
the Windows build folder. Substitute the host PC's LAN IPv4 address.

```powershell
.\LobbyServer\CloudberryKingdom.LobbyServer.exe --urls "http://127.0.0.1:5050;http://192.168.1.50:5050"
```

Launch the Windows game normally. On macOS, open **Join Windows Lobby.command**
and enter the Windows PC's IP, IP with port, or full HTTP URL. A bare IP uses
port 5050. Enter one address, for example `192.168.1.50`. On another Windows
or Linux client, set `CLOUDBERRY_LOBBY_URL` before launching.

1. On both computers, choose **Story** or **Free Play**, then **Online Co-op**.
2. Enter your username. **Change Username** lets you edit the name before
   hosting or joining. The game remembers it on that computer.
3. Host a **Private Lobby** and share its code, or use **Browse Public Lobbies**
   for a public room on the same service. The four seats show usernames and
   ready status.
4. With at least two players ready, the host chooses a chapter or configures
   the Free Play level and starts it. Both games simulate the same level and
   apply the same set of player inputs. Use matching game and server builds.

During a match the server allows a short window for each player's input.
Missing inputs count as no buttons or movement, and a client can catch up
after a brief interruption. An inactive player drops out after about three
seconds while everyone still connected keeps playing. If your game loses
access to the lobby server, it continues the current level solo. A dropped
player can join a new lobby for the next match.

This preview targets devices on the same LAN. Online Story skips cutscene
playback and uses temporary player profiles, so this session does not advance
local Story progress. The focused desktop game shows its own mouse pointer
in mouse-driven menus.

Run the lobby service integration tests from the Revival checkout
with `python -B -m unittest discover -s tests/lobbies -v`.

---

## Legal / "Bring Your Own Source"

Pwnee Studios published Cloudberry Kingdom's full source **and assets** on their own GitHub
([PwneeStudios/Cloudberry-Kingdom](https://github.com/PwneeStudios/Cloudberry-Kingdom)), but
**without a license**. Under default copyright that means "all rights reserved," so the game's
code and assets **cannot be redistributed** here. This repo therefore follows the same model
PortMaster uses for commercial games: **you supply the game, we supply the tooling.**

The desktop preview fetches the pinned game revision from Pwnee Studios via
a Git submodule. For the manual build workflow, clone it separately.

```bash
git clone https://github.com/PwneeStudios/Cloudberry-Kingdom.git
```

If you are the rights holder (or know them): adding a permissive `LICENSE` (MIT/BSD/CC0) to that
repo would let the community distribute finished builds and submit the handheld port to
PortMaster. See the issue template idea in [`docs/TECHNICAL.md`](docs/TECHNICAL.md).

---

## Prerequisites

These prerequisites apply to the original .NET 8 Windows build. Use the
[desktop preview steps](#net-10-desktop-preview) for .NET 10.

| Tool | Why | Install (Windows) |
|---|---|---|
| **.NET 8 SDK** | build the game (`dotnet`) | `winget install Microsoft.DotNet.SDK.8` |
| **MonoGame Content Builder** | textures/audio → `.xnb` | `dotnet tool install -g dotnet-mgcb` |
| **ffmpeg** | `.wma`→`.ogg`, `.wmv`→`.ogv`, texture resize | `winget install Gyan.FFmpeg` |
| **Windows 10/11 SDK** | `fxc.exe` compiles shaders to `fx_2_0` | (ships with VS / Windows SDK) |
| **Inno Setup 6** (optional) | Windows installer | `winget install JRSoftware.InnoSetup` |
| **FNA** | the XNA reimplementation | see below |
| **Cloudberry Kingdom source** | the game | see [Legal](#legal--bring-your-own-source) |

### FNA

```bash
git clone --depth 1 https://github.com/FNA-XNA/FNA.git
cd FNA
git submodule update --init --depth 1 lib/SDL2-CS lib/SDL3-CS lib/FAudio lib/Theorafile lib/dav1dfile
```
FNA's native libraries (`SDL3.dll`, `FNA3D.dll`, `FAudio.dll`, `libtheorafile.dll`, …) come from
[fnalibs-dailies](https://github.com/FNA-XNA/fnalibs-dailies). A public download for the latest
build is available via nightly.link:
`https://nightly.link/FNA-XNA/fnalibs-dailies/workflows/ci/main/fnalibs.zip`
Put the platform folders (`x64/`, `lib64/`, `libaarch64/`, `D3D12/`) under `build/fnalibs/`.

---

## Quick start (Windows, .NET 8)

Assuming this repo, `Cloudberry-Kingdom/`, and `FNA/` are siblings:

```
GitHub/
  cloudberry-kingdom-fna-revival/   <- this repo
  Cloudberry-Kingdom/               <- git clone of Pwnee's source
  FNA/                              <- git clone of FNA
```

```powershell
# 1. Apply patches + deploy the project files and build/ scripts into your game clone
pwsh scripts/apply_patches.ps1 -GameRepo ..\Cloudberry-Kingdom

# ...then work from inside the clone (the scripts expect its layout):
cd ..\Cloudberry-Kingdom

# 2. Build all content (shaders, textures, audio, music, video, data)
pwsh build/build_content.ps1            # writes Game/BuiltContent

# 3. Self-contained release -> dist/CloudberryKingdom
pwsh build/build_release.ps1 -SkipContent

# 4. (optional) installer -> dist/CloudberryKingdom-Setup-<ver>.exe
pwsh build/build_installer.ps1
```

Run it: `dist/CloudberryKingdom/CloudberryKingdom.exe`
(Put `fnalibs/` under `Cloudberry-Kingdom/build/fnalibs` before step 2/3 — see [Prerequisites](#prerequisites).)

## Quick start (R36S / ArkOS)

See [`docs/R36S.md`](docs/R36S.md) for the full handheld guide (PortMaster runtime, the "Anders"
performance mode, HackSDL, controls). In short:

```powershell
pwsh build/build_content_r36s.ps1       # 40%-resized textures -> BuiltContent-R36S
pwsh build/build_r36s_port.ps1          # assembles dist/CloudberryKingdom-Port
```
Copy `Cloudberry Kingdom.sh` + `cloudberry/` into your device's `/roms/ports/` and launch it
from the **Ports** menu.

---

## Repository layout

```
build/                 Build scripts (PowerShell + the R36S launcher/port.json)
patches/               Unified-diff patches + the SDK-style .csproj files (our work)
scripts/               apply_patches helpers
docs/
  TECHNICAL.md         The full engineering writeup (how every problem was solved)
  R36S.md              Handheld-specific guide
LICENSE                MIT (covers THIS repo's original content only)
NOTICE.md              Attribution + what you may/may not redistribute
```

---

## Credits & thanks

- **Pwnee Studios** — for making Cloudberry Kingdom and publishing its source and assets.
- **[FNA](https://fna-xna.github.io/)** (flibitijibibo & contributors) — XNA reimplemented, beautifully.
- **[PortMaster](https://portmaster.games/)** and the **Dust: An Elysian Tail** porter (JanTrueno) —
  the FNA-on-Mono handheld runtime pattern this project follows.
- **MojoShader**, **FAudio**, **Theorafile**, **SDL** — the native backends that make it all run.
- **Claude (Anthropic)** — AI pair-programmer for the whole revival: the XNA→FNA migration, the
  content/shader/audio/video pipeline, the on-device debugging, and the R36S / Mono / PortMaster port.

## License

The **original content of this repository** (build scripts, patches, docs) is released under the
**MIT License** — see [`LICENSE`](LICENSE). This license does **not** and **cannot** cover
Cloudberry Kingdom itself, which remains © Pwnee Studios.
