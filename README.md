# Marked One GPS (Linux) 🍴

> **This repository is a fork of [Stalker Vodka GPS](https://github.com/Razzmatazzz/stalker-gps) by
> Razzmatazzz (GPL-2.0).** The `main` branch is identical to the original (see
> [`README-upstream.md`](README-upstream.md)); the **`linux`** branch (this fork's default branch)
> holds the Linux port described below — implemented by **Mistral Large 4** (Mistral AI), 2026.
> See [`NOTICE`](NOTICE) and [`LICENSE`](LICENSE).

**Marked One GPS** shows your live position in **S.T.A.L.K.E.R. 2: Heart of Chornobyl** (running under
Steam/Proton on Linux) on the online map at [stalker.vodka/map](https://stalker.vodka/map). The app
reads the player's position and heading from the game process memory and sends them to the map over a
local WebSocket server (`ws://localhost:41347`): your marker moves on the map while you play.

> 🎮 The name comes from "**Marked One**", the protagonist of S.T.A.L.K.E.R. 2.

## 🧬 Relation to the original project

- **Original**: <https://github.com/Razzmatazzz/stalker-gps> — commit
  `3783231862c01425fe72bdd53cc4be8d175f47d9` ("Version 1.6"), license **GPL-2.0**.
- This fork carries the original code **unmodified** in [`StalkerGPS/`](StalkerGPS/) (the Windows WPF app).
- The Linux port lives in [`StalkerGPS.Linux/`](StalkerGPS.Linux/) — **implemented by Mistral Large 4
  (Mistral AI)** — and **links the source files of `StalkerGPS/` as-is**: only `Program.cs` (console
  UI) and `Memory/LinuxProcessMemory.cs` (memory access via `/proc`) are new.

## 📁 Structure (branch `linux`)

| Path | Role |
| --- | --- |
| `StalkerGPS/` | Original Windows project, **unmodified** (upstream) |
| `StalkerGPS.Linux/` | Linux port: `Program.cs` + `Memory/LinuxProcessMemory.cs` + a csproj linking `../StalkerGPS/` |
| `build.sh` | Builds and publishes the standalone executable into `dist/` |
| `marked-one-gps.sh` | Launcher (`./marked-one-gps.sh [options]`) |
| `marked-one-gps.desktop` / `marked-one-gps.png` | Application menu entry + icon (replace `@INSTALL_DIR@` with the absolute install path) |
| `99-marked-one-gps.conf` | Optional sysctl file to allow reading the game's memory |
| `NOTICE` / `LICENSE` | Attribution to the original project / GPL-2.0 license |
| `dist/` | Published executable (git-ignored; distributed via Releases) |

## ⚙️ Requirements

- S.T.A.L.K.E.R. 2 installed and running via Steam (Proton).
- To **read the game's memory**: run `sudo sysctl -w kernel.yama.ptrace_scope=0` once
  (or `sudo cp 99-marked-one-gps.conf /etc/sysctl.d/ && sudo sysctl --system` to make it permanent),
  or start the app with `sudo`.
- To **build**: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
  To **run** the published binary: nothing else (self-contained).

## 🔨 Build

```bash
git clone -b linux https://github.com/<your-username>/stalker-gps.git   # this fork, linux branch
cd stalker-gps
./build.sh          # produces dist/marked-one-gps (standalone linux-x64 executable, ~70 MB)
```

## ▶️ Usage

```bash
./marked-one-gps.sh            # or directly: ./dist/marked-one-gps
```

1. Start the app (before or after the game; it waits for the game on its own).
2. Play. Once you load a save, the status switches to **Tracking** and the X/Y/Z coordinates update live.
3. Open the URL printed at startup in your browser, e.g.:

   ```
   https://stalker.vodka/map?connect=41347&lang=en
   ```

   (`--open` opens the map automatically via `xdg-open`.) `Ctrl+C` quits.

### Options

```
--port N        WebSocket port for the map (default: 41347)
--lang CODE     Language (en, fr, de, uk, ru, ... — the map's 18 languages)
--process NAMES Game process names, comma-separated, without .exe
                (default: Stalker2-Win64-Shipping,Stalker2-WinGDK-Shipping)
--poll MS       How often to read the position while playing, in ms (default: 50)
--check S       How often to look for the game while it isn't running, in s (default: 5)
--open          Opens the map in the browser at startup
--help          Help
```

Persistent settings: `~/.local/share/StalkerGPS/settings.json`
(same fields as the original Windows app).

## 🔧 Differences from the original Windows version

The core is identical (same trackers: position via the Unreal GWorld/GObjects/GNames structures,
doors, spawns, stashes, artifacts, quests, barricades; same WebSocket server and protocol — the
stalker.vodka map sees no difference). Only these change:

- **Memory access** (`StalkerGPS.Linux/Memory/LinuxProcessMemory.cs`): `ReadProcessMemory` /
  `VirtualQueryEx` replaced by `pread()` on `/proc/<pid>/mem` and `/proc/<pid>/maps` (the game under
  Proton is still an ordinary Linux process); module base and PE sections come from
  `/proc/<pid>/maps` plus the PE header mapped at that base; process discovery scans
  `/proc/*/cmdline` (Proton's Windows-style "S:\..." paths are handled).
- **UI**: a **console app** (`Program.cs`) instead of the WPF window. The WebView2 overlay on top of
  the game and the Windows tray icon don't exist on Linux; the map is used in the browser, just like
  the Windows version without overlay.

## 🔒 Privacy

Same as the original version: the app only **reads** the game's memory (it never writes anything and
never touches save files). Nothing is sent over the Internet, except downloading the map's public data
from `assets.stalker.vodka` (cached in `~/.local/share/StalkerGPS/`). The WebSocket server only listens
on `localhost` and only accepts the origins `https://stalker.vodka` and `http://localhost:3000`.

## 📜 License

**GNU GPL-2.0**, same as the original project (see [`LICENSE`](LICENSE)). You may copy, modify and
distribute this software freely, provided you keep this license and the copyright notices, and provide
the corresponding source code with any binary (see [`NOTICE`](NOTICE)).

## 📡 WebSocket protocol (for map developers)

Identical to the original app's, documented in [the original README](README-upstream.md):
`ws://localhost:41347`, JSON messages `language`, `status`, `position`, `doors`, `spawns`, `stashes`,
`artifacts`, `objectives`, `barricades`, `mapControls`, `mapState`, `mapCommand`.
