<div align="center">

<img src="./.github/logo.png" width="96" alt="TinyHand logo" />

# TinyHand

[![Latest release](https://img.shields.io/github/v/release/OmiChrome/tinyhand-win?display_name=tag&sort=semver&cacheSeconds=3600)](https://github.com/OmiChrome/tinyhand-win/releases/latest)
[![Platform: Windows, Linux and macOS](https://img.shields.io/badge/platform-Windows_|_Linux_|_macOS-lightgrey)](https://github.com/OmiChrome/tinyhand-win/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](./LICENSE)

A tiny hand on a stick to point at things on your screen.<br />
Windows and Linux port, and a lighter Mac build, of [nilbuild/tinyhand](https://github.com/nilbuild/tinyhand).

<img src="./.github/banner.jpg" alt="TinyHand: a tiny hand for your screen" />

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-0078D4?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-win-Setup.exe)
[![Download for Linux](https://img.shields.io/badge/Download_for_Linux-8754f2?style=for-the-badge&logo=linux&logoColor=white)](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-linux-x86_64.AppImage)
[![Download for Mac](https://img.shields.io/badge/Download_for_Mac-000000?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-mac.dmg)
[![Visit website](https://img.shields.io/badge/Visit_website-ffffff?style=for-the-badge&logo=googlechrome&logoColor=black)](https://omichrome.github.io/tinyhand-win/)

Works on Windows 10 and 11, on Linux with X11 or Wayland (64-bit), and on macOS 13 or later (Apple silicon and Intel).

## How to use

| | |
|---|---|
| Click the tray icon or press **Ctrl+Alt+A** | Turn it on or off |
| Right-click the tray icon | Open the menu and settings |
| Click | Tap without clicking what's underneath |
| Click and drag | Draw on the screen |
| Hold **Alt** and click | Click normally |
| **Ctrl+Alt+X** | Clear your drawing |
| **Esc** | Put it away and get your cursor back |

When it's on, a small toolbar at the bottom of the screen lets you<br />
switch between 36 hands and a laser dot, change the ink colour, mute the sound, or close it.

## Linux

</div>

**Arch Linux:** download [the package](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/tinyhand-linux-x86_64.pkg.tar.zst) and install it:

```bash
curl -LO https://github.com/OmiChrome/tinyhand-win/releases/latest/download/tinyhand-linux-x86_64.pkg.tar.zst
sudo pacman -U tinyhand-linux-x86_64.pkg.tar.zst
```

**Anything else** (glibc 2.35 or newer): the [AppImage](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-linux-x86_64.AppImage): make it executable and run it. If it asks for FUSE, install `fuse2`. There is also a plain [tar.gz](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-linux-x86_64.tar.gz).

It works the same as on Windows, except where the desktop decides otherwise:

| Desktop | Ctrl+Alt+A and the other shortcuts |
|---|---|
| X11 | Work by themselves |
| KDE Plasma, Sway, Hyprland | Work by themselves |
| Other Wayland desktops with layer-shell (niri, labwc, Wayfire...) | Make a key run `tinyhand toggle` in the desktop's own settings. While the pointer is on, typing goes to TinyHand |
| GNOME on Wayland | Experimental, through Xwayland. The X11 session works best |

- On Wayland, scrolling reaches the app only while you hold **Alt**, and a menu stays usable only as long as you hold it.
- Where the window manager moves windows with Alt+click (Xfce, Openbox...), hold **Ctrl** to click for real. You can pick the key in Settings.
- Opening at sign-in is off until you turn it on in Settings.
- Every download looks for new versions by itself and installs them when you restart or quit TinyHand; you can turn that off in Settings. The Arch package goes through `pacman`, so it asks for your password first (this needs `polkit`; without it, TinyHand shows you the command). Version 1.1.0 of the Arch package and the tar.gz can't do this yet: install a newer one once by hand.
- Commands for scripts and key bindings: `tinyhand toggle`, `on`, `off`, `clear`, `settings`, `update`, `status`, `quit`.

<div align="center">

## Mac

</div>

Open [TinyHand-mac.dmg](https://github.com/OmiChrome/tinyhand-win/releases/latest/download/TinyHand-mac.dmg) and drag TinyHand to Applications. The keys are **⌃⌥A**, **⌃⌥X** and **⌥** instead of Ctrl+Alt+A, Ctrl+Alt+X and Alt.

- There is no Apple developer account behind this build, so macOS blocks the first start: open **System Settings › Privacy & Security**, scroll down and choose **Open Anyway**.
- TinyHand then asks for **Accessibility**, which it needs to turn clicks into taps. macOS ties that to one exact version, so it asks again after each update.
- It updates itself like the others.
- It is a separate app from the [original](https://tinyhand.app), which is signed by its author. Don't keep both in Applications: they have the same name.

<div align="center">

## Build it yourself

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then run:

`git clone --recurse-submodules https://github.com/OmiChrome/tinyhand-win`<br />
`dotnet run --project tinyhand-win/src/TinyHand` (Windows)<br />
`dotnet run --project tinyhand-win/src/TinyHand.Linux` (Linux)<br />
`tinyhand-win/scripts/pack-mac.sh` (Mac, with Xcode)

The original app lives in the `tinyhand` folder.<br />
Run `scripts/sync-upstream.ps1` to pull its latest changes.<br />
Change `VERSION` on `main` to publish a new release.

## Credits

Based on [TinyHand](https://github.com/nilbuild/tinyhand) by [nilbuild](https://github.com/nilbuild).<br />
The hand images and sounds come from the original project.<br />
The icons in the Linux app are from [Lucide](https://lucide.dev) (ISC License).

## License

MIT. See [LICENSE](LICENSE).

</div>
