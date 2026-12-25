<p align="center">
  <img src="https://raw.githubusercontent.com/OmiChrome/tinyhand-win/main/.github/logo.png" width="96" alt="TinyHand" />
</p>

<h1 align="center">TinyHand {{VERSION}}</h1>

<p align="center">A tiny hand on a stick that points at things on your screen, on Windows, Linux and the Mac.</p>

<p align="center">
  <a href="https://github.com/OmiChrome/tinyhand-win/releases/download/v{{VERSION}}/TinyHand-win-Setup.exe"><img src="https://img.shields.io/badge/Download-Installer-0078D4?style=for-the-badge&logo=windows&logoColor=white" alt="Download installer" /></a>
  &nbsp;
  <a href="https://github.com/OmiChrome/tinyhand-win/releases/download/v{{VERSION}}/TinyHand-win-Portable.zip"><img src="https://img.shields.io/badge/Download-Portable-555555?style=for-the-badge&logo=windows&logoColor=white" alt="Download portable zip" /></a>
  <br /><br />
  <a href="https://github.com/OmiChrome/tinyhand-win/releases/download/v{{VERSION}}/TinyHand-linux-x86_64.AppImage"><img src="https://img.shields.io/badge/Linux-AppImage-8754f2?style=for-the-badge&logo=linux&logoColor=white" alt="Download the Linux AppImage" /></a>
  &nbsp;
  <a href="https://github.com/OmiChrome/tinyhand-win/releases/download/v{{VERSION}}/tinyhand-linux-x86_64.pkg.tar.zst"><img src="https://img.shields.io/badge/Arch_Linux-Package-1793D1?style=for-the-badge&logo=archlinux&logoColor=white" alt="Download the Arch Linux package" /></a>
  <br /><br />
  <a href="https://github.com/OmiChrome/tinyhand-win/releases/download/v{{VERSION}}/TinyHand-mac.dmg"><img src="https://img.shields.io/badge/Mac-Disk_image-000000?style=for-the-badge&logo=apple&logoColor=white" alt="Download the Mac disk image" /></a>
</p>

<p align="center"><sub>Windows 10 or later, Linux with X11 or Wayland, or macOS 13 or later · every download updates itself</sub></p>

<p align="center">
  <b>Ctrl+Alt+A</b> on/off &nbsp;·&nbsp; <b>Click</b> to tap &nbsp;·&nbsp; <b>Drag</b> to draw &nbsp;·&nbsp; <b>Alt+Click</b> for real &nbsp;·&nbsp; <b>Esc</b> to exit
</p>

<p align="center"><sub>On a Mac: ⌃⌥A and ⌥+Click. macOS blocks the first start; allow it in System Settings › Privacy &amp; Security › Open Anyway.</sub></p>

<h3 align="center">How it's made</h3>

<p align="center">
  C# and .NET 10 · the hand is drawn on the GPU with Direct2D and DirectComposition<br />
  a low-level mouse hook turns clicks into taps · WPF Fluent settings · Velopack updates<br />
  on Linux: X11 or the Wayland layer-shell, drawn with Skia · Avalonia settings · native code, no runtime needed<br />
  on the Mac: the original Swift app, lighter and without extra frameworks
</p>

<p align="center"><sub>Based on <a href="https://github.com/nilbuild/tinyhand">TinyHand</a> by <a href="https://github.com/nilbuild">nilbuild</a> · MIT License</sub></p>
