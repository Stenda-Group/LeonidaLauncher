<p align="center">
  <img src="docs/banner.svg" alt="Leonida Launcher" width="100%">
</p>

<p align="center">
  <a href="https://github.com/Stenda-Group/LeonidaLauncher/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/Stenda-Group/LeonidaLauncher?label=download&style=for-the-badge&color=ff4f93"></a>
  <img alt="Windows" src="https://img.shields.io/badge/Windows-10%20%7C%2011-ffa04a?style=for-the-badge">
  <img alt="Ports" src="https://img.shields.io/badge/LarpCity%20·%20VODKA%20·%20CNF-8b5cff?style=for-the-badge">
  <img alt="Languages" src="https://img.shields.io/badge/EN%20·%20FR%20·%20ES%20·%20IT%20·%20RU-ffd166?style=for-the-badge&labelColor=1c0b3a">
</p>

<p align="center"><b>One launcher for every GTA VI PC port.</b><br>
It finds your ports, downloads and updates them, and puts every setting one click away. One file, no install, five languages.</p>

<p align="center">
  <img src="docs/demo.gif" alt="Leonida Launcher in action" width="92%">
</p>

## What it does

| | |
|---|---|
| ▶️ **Play** | Starts LarpCity, VODKA or CNF with the port's own launch line: Series X or S preset, data profile, intro videos, game folder, and a true ultrawide picture (built into VODKA, through VI-Ultrawide on the others). |
| 📦 **Ports** | Detects the ports on your PC, downloads the ones you miss from their GitHub releases and keeps them up to date, with a backup you can roll back to. Each card shows its own updates; a port you no longer want goes to the Recycle Bin. |
| 🎯 **Advice** | Reads your graphics card and tells you which port, preset and frame generation suit it. |
| ⚡ **Frame generation** | NGX or NVIDIA Streamline, plus MFG Unlocker and Intel XeSS as options, fetched for you. |
| 🎛️ **Settings** | Every setting the port exposes, searchable, with the port's own descriptions. |
| ⌨️ **Controls** | Key remapping: click a key to replace it, add a second one, bind mouse buttons. |
| 🧩 **Mods** | The port's `mods` folder: add, switch off or remove `.dll` / `.asi` mods, and start the game with or without them. |
| 💾 **Saves** | Your saves per data profile, with mission and completion. Enable, disable, import, or copy them from one port to another, or let the launcher keep the same saves on every port: nothing is ever edited or deleted. |
| 🔄 **Self-update** | A newer launcher installs itself when you open it. |

## How to use it

1. **[Download `LeonidaLauncher.exe`](https://github.com/Stenda-Group/LeonidaLauncher/releases/latest)** and double-click it.
2. No port yet? Take the one recommended for your card and press **Install**. Then point the launcher to your game folder.
3. Press **Play**.

> Windows may say the app is from an unknown publisher: click *More info* → *Run anyway*.
> The app needs Microsoft Edge WebView2, already present on Windows 10 and 11.

## Good to know

- **The game is not included and never downloaded.** You need your own game files; the launcher only starts the port on them.
- Ports and extras come straight from their authors' GitHub releases, checked by SHA-256 before anything is installed.
- CNF publishes source code only: a CNF folder already on your PC is detected and started like the others.
- Intel XeSS is read by VODKA only.
- Not affiliated with Rockstar Games, Take-Two Interactive or the port projects.

## Build

.NET 9 SDK, with [Leonida Save Editor](https://github.com/Stenda-Group/LeonidaSaveEditor) cloned next to this folder (its save reader is compiled in).

```powershell
powershell -ExecutionPolicy Bypass -File tools\build.ps1      # dist\LeonidaLauncher.exe
dist\LeonidaLauncher.exe --self-test report.txt               # offline checks on throw-away folders
powershell -ExecutionPolicy Bypass -File tools\release.ps1 -Notes "What changed"   # after raising <Version>
```

## Credits

Ports: [LarpCity](https://github.com/larpcity/larp) · [VODKA](https://github.com/skuza-oss/vodka).
Extras: [NVIDIA Streamline](https://github.com/NVIDIA-RTX/Streamline) · [MFG Unlocker](https://github.com/dashdogy/MFG-Unlocker) · [Intel XeSS](https://github.com/intel/xess).
None of them is bundled: each is downloaded from its own releases, on your request.
