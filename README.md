# Cloudberry Kingdom — FNA Revival (PC / Linux / R36S)

Build tooling and source patches that revive **Cloudberry Kingdom** (Pwnee Studios, 2013)
on modern **Windows/Linux** via [FNA](https://fna-xna.github.io/), and on the
**Anbernic R36S** handheld (ArkOS) via the PortMaster FNA-on-Mono runtime.

The original game runs on the long-dead **XNA Framework**, so it won't build or run on a
modern machine as-is. This project migrates it to FNA (an actively-maintained,
cross-platform XNA4 reimplementation) and rebuilds all of its content with an open toolchain.

> Revival tracks build tooling, patches, original extension code, documentation, and Git
> submodule pointers. The game source and assets come directly from Pwnee Studios' repository
> and are used in your local build. See [Legal / "Bring Your Own Source"](#legal--bring-your-own-source).

---

## What you get

| Target | Result |
|---|---|
| **Windows** | Self-contained `.exe` (no .NET install needed), Vulkan via FNA3D, optional Inno Setup installer |
| **Linux** | Same self-contained approach (`linux-x64`); native libs vendored by FNA |
| **R36S / ArkOS** | A PortMaster port (`cloudberry/` + `.sh`) running on Mono + classic SDL2 FNA + GLES, **full-speed** |

Everything is reproducible from scripts in [`build/`](build/). The full story of *how* and *why*
each piece works is in [`docs/TECHNICAL.md`](docs/TECHNICAL.md) (recommended reading).

## .NET 10 desktop preview

For the Windows preview, use Git, Python 3.11+, PowerShell 7, the .NET 10 SDK,
FFmpeg, the MonoGame Content Builder, and the Windows SDK. The Git submodules pin the game's
[`2223d1c` revision](https://github.com/PwneeStudios/Cloudberry-Kingdom/tree/2223d1ce996567c2efbd2a35b400287e25f2e215)
and [FNA 26.12](https://github.com/FNA-XNA/FNA/tree/26.12).

From a Git checkout of Revival, prepare the preview.

```powershell
py -3 scripts/apply_desktop_preview.py
```

The script initializes both submodules, including FNA's dependencies, and
applies the patches in the ignored `deps/desktop-game` worktree. Extract the
[Windows native libraries](https://nightly.link/FNA-XNA/fnalibs-dailies/actions/artifacts/16034056229.zip)
into `deps/desktop-game/build/fnalibs/`, then build.

```powershell
Set-Location deps/desktop-game
pwsh build/build_release.ps1
```

If you use a tooling ZIP or already have the game and FNA cloned as siblings,
pass your clean game checkout as the script's argument.

From `dist/CloudberryKingdom`, open `Start-CloudberryKingdom-Fullscreen.cmd`
for fullscreen or `Start-CloudberryKingdom.cmd` for a windowed launch with
startup logs. The game's Options menu can also change fullscreen.

The preview uses the active controller to show Xbox, PlayStation, or Nintendo
Switch button icons. Switch prompts follow the physical button positions used
by FNA. For example, the bottom face button displays **B** on a Switch Pro
Controller.

To test **Online Co-op**, run `Start-Lobby-Server.cmd` and leave it running.
The preview supports private rooms joined by code, a public lobby browser,
and a ready roster. For another computer on the LAN, run the lobby server
with `--urls http://<host-LAN-IP>:5050` and set `CLOUDBERRY_LOBBY_URL` to
that same URL before starting each game client. Networked levels are pending.

On macOS, install the .NET 10 SDK and the Xcode Command Line Tools. Prepare
the submodules and point the packager at the `BuiltContent` folder from your
own build.

```bash
python3 scripts/apply_desktop_preview.py
python3 scripts/build-macos.py --game-repo deps/desktop-game \
  --content /path/to/BuiltContent --output CloudberryKingdom-mac-arm64.zip
```

Pass `--arch x64` for an Intel Mac. In the bundle's folder, open
**Join Windows Lobby.command** to enter the Windows host's LAN URL.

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

## Quick start (Windows / Linux)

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
