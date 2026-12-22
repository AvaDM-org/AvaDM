<p align="center">
  <img src="docs/readme/hero.webp" alt="AvaDM: download anything, faster. A free, open-source download manager for Windows, Linux and macOS." width="100%">
</p>

<p align="center">
  <a href="https://github.com/AvaDM-org/AvaDM/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/AvaDM-org/AvaDM?style=flat-square&label=latest&color=56BDDC"></a>
  <a href="https://github.com/AvaDM-org/AvaDM/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/AvaDM-org/AvaDM/total?style=flat-square&color=5FD8A0"></a>
  <img alt="Windows, Linux and macOS" src="https://img.shields.io/badge/Windows%20%C2%B7%20Linux%20%C2%B7%20macOS-1c222b?style=flat-square">
  <a href="LICENSE"><img alt="License: GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-1c222b?style=flat-square"></a>
</p>

<h3 align="center">
  <a href="https://github.com/AvaDM-org/AvaDM/releases/latest">Download AvaDM</a>
  &nbsp;·&nbsp;
  <a href="#a-quick-tour">Take the tour</a>
  &nbsp;·&nbsp;
  <a href="#getting-help">Get help</a>
</h3>

<br>

**AvaDM** is a free download manager for your computer. Give it a link and it fetches the file faster than your browser, keeps going if your connection drops, and lets you pause today and finish tomorrow. Queue up a pile of downloads, have them run overnight, and come back to everything done.

No ads, no account, no tracking. Just your downloads.

<br>

<p align="center">
  <img src="docs/readme/launch.gif" alt="A 25-second tour of AvaDM: one file downloads over five connections at once, a link is added and started, a download is paused and resumed, and a night queue is set to shut the computer down when it finishes. Then the whole app changes colour as each theme is picked, a new orange theme is made in the theme designer, and it ends on 'Free and open source for Windows, Linux and macOS'." width="100%">
</p>

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/main-dark.webp">
  <img src="docs/readme/main-light.webp" alt="The AvaDM window: a list of downloads showing one running at 2.8 MB/s, one paused, one queued and several completed, with details for the selected download below.">
</picture>

<br>

## Why AvaDM?

<table>
  <tr>
    <td width="33%" valign="top">
      <h4>⚡ Faster downloads</h4>
      AvaDM splits each file into several pieces and downloads them side by side, so big files finish sooner.
    </td>
    <td width="33%" valign="top">
      <h4>⏯️ Pause anytime</h4>
      Stop a download and pick up where you left off, even after closing the app or restarting your computer.
    </td>
    <td width="33%" valign="top">
      <h4>🔁 Doesn't give up</h4>
      If your Wi-Fi drops or a server hiccups, AvaDM waits a moment and tries again on its own.
    </td>
  </tr>
  <tr>
    <td valign="top">
      <h4>🌙 Works while you sleep</h4>
      Schedule downloads for the night or the weekend, then let AvaDM shut down your computer when it's done.
    </td>
    <td valign="top">
      <h4>🐢 Polite to your internet</h4>
      Set a speed limit so videos, games and calls keep working while files download in the background.
    </td>
    <td valign="top">
      <h4>🎨 Yours to restyle</h4>
      Pick a light or dark theme, or <a href="#make-it-yours">design your own</a> and have the whole app match it.
    </td>
  </tr>
</table>

<br>

## A quick tour

### Add a download in seconds

Copy a link, then click **Add download** (or just press <kbd>Ctrl</kbd> + <kbd>V</kbd> in the AvaDM window). AvaDM checks the link for you, shows the file's name and size and whether it can be paused, and tells you if there's enough free space. Click **Start** and you're done.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/add-download-dark.webp">
  <img src="docs/readme/add-download-light.webp" alt="The Add download window, with a link filled in, the file name, the save folder and a Start now button.">
</picture>

### Drag, drop, or paste a whole list

Drop a link, some text full of links, or a `.txt` file onto AvaDM. If it finds more than one link, you get a checklist to pick the ones you want and start them all at once.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/readme/drop-dark.webp">
        <img src="docs/readme/drop-light.webp" alt="Dragging links over the AvaDM window shows a 'Drop to add download' area.">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/readme/import-dark.webp">
        <img src="docs/readme/import-light.webp" alt="The Import downloads window lists several links with checkboxes, sizes and a Start button.">
      </picture>
    </td>
  </tr>
</table>

### Plan your downloads

Put downloads in a **queue** and decide when it runs: every weeknight from 1 AM to 7 AM, only on weekends, or just once at a time you pick. You can also limit how many files download at the same time, so the rest wait their turn.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/scheduler-dark.webp">
  <img src="docs/readme/scheduler-light.webp" alt="The Scheduler: a 'Night queue' set to run Monday to Friday from 01:00 to 07:00.">
</picture>

### Keep the rest of your internet fast

Click **Speed limit** at the bottom of the window to cap how fast AvaDM downloads. The change applies straight away, even to downloads that are already running.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/speed-limit-dark.webp">
  <img src="docs/readme/speed-limit-light.webp" alt="The speed limit popup, with the total speed limit switched on and set to 5 MB/s.">
</picture>

### Walk away and let it finish

Tell a queue what to do when everything in it is done: quit AvaDM, put the computer to sleep, or shut it down. You get a 30-second warning first, in case you're still at your desk and want to cancel.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/when-finished-dark.webp">
  <img src="docs/readme/when-finished-light.webp" alt="A small notice in the corner: 'Shutting down in 28 s. Night queue finished, 3 downloads completed', with Shut down now and Cancel buttons.">
</picture>

### Make it yours

AvaDM comes with four themes: **Dark glass**, **Frost**, **Cherry dark** and **Grape dark**. Pick one in **Settings > Appearance** and the whole app changes straight away.

<img src="docs/readme/themes.webp" alt="The AvaDM window in its four built-in themes: Dark glass with blue accents, the light Frost theme, red Cherry dark and purple Grape dark.">

**Want your own colours?** Click **New theme** to open the theme designer. No design skills needed:

- **Start from one colour.** Choose a ready-made palette and AvaDM works out the rest to match, in dark or light.
- **Click what you want to change.** Click any part of the live preview, such as a button or a progress bar, and pick a new colour for it.
- **Experiment freely.** Undo and redo as much as you like. Your app keeps its current look until you save.
- **Keep it readable.** AvaDM warns you if a colour makes text hard to read.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/theme-designer-dark.webp">
  <img src="docs/readme/theme-designer-light.webp" alt="The theme designer: ready-made palettes and a list of colours on the left, a live preview of the app in the middle, and a colour picker with a contrast check on the right.">
</picture>

Themes are small files, so you can export yours to share it, or import one someone else made by dropping it onto the window. You can also set how see-through the window is with the **Glass effect** slider.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/appearance-dark.webp">
  <img src="docs/readme/appearance-light.webp" alt="The Appearance settings, with cards for the four built-in themes, a New theme button and a Glass effect slider.">
</picture>

### And the little things

- **Lives in your system tray.** Turn this on and closing the window keeps AvaDM working quietly; click the tray icon to bring it back.
- **Starts with your computer** if you want it to, so scheduled downloads never get missed.
- **Remembers everything.** Your list of downloads is saved, and anything interrupted can be resumed with one click.
- **Stays up to date.** AvaDM lets you know when a new version is out and, in most cases, installs it for you with one click.
- **Helps when something breaks.** If AvaDM ever crashes, it opens a ready-made bug report so you don't have to describe it from scratch.

<br>

## Download

Get the newest version from the **[Releases page](https://github.com/AvaDM-org/AvaDM/releases/latest)**. Not sure which file to pick? Use this table:

| Your computer | Pick this file | Then |
| --- | --- | --- |
| **Windows** | `…-win-x64-setup.exe` | Run it and follow the steps. It adds AvaDM to your Start menu. |
| Windows, no install | `…-win-x64-portable.zip` | Unzip it anywhere (even a USB stick) and open `AvaDM`. |
| **Ubuntu, Debian, Mint** | `…-linux-amd64.deb` | Double-click it to open your software installer. |
| **Any other Linux** | `…-linux-x86_64.AppImage` | Make it executable (right-click > Properties > Permissions), then double-click. |
| Linux, no install | `…-linux-x64.tar.gz` | Extract it and run `AvaDM`. Settings can add it to your app menu. |
| **Mac with Apple chip** (M1 and newer) | `…-osx-arm64.dmg` | Open it and drag AvaDM into Applications. |
| **Mac with Intel chip** | `…-osx-x64.dmg` | Open it and drag AvaDM into Applications. |

> [!NOTE]
> **Seeing a security warning?** AvaDM isn't signed with a paid certificate yet, so your system may not recognise it. On **Windows**, click *More info* > *Run anyway*. On **macOS**, right-click the app, choose *Open*, then *Open* again. You only need to do this once.

> [!TIP]
> macOS support is newer and less tested than Windows and Linux. If something looks off on your Mac, please [let us know](https://github.com/AvaDM-org/AvaDM/issues/new).

<br>

## Questions

<details>
<summary><b>Is AvaDM really free?</b></summary>
<br>
Yes. AvaDM is free and open-source: no ads, no trial, no premium version, and no account to sign up for. Anyone can read its source code, which lives right here.
</details>

<details>
<summary><b>What can it download?</b></summary>
<br>
Any direct link to a file that starts with <code>http://</code> or <code>https://</code>: installers, videos, disk images, archives, and so on. It doesn't download torrents, and it can't save videos from streaming sites like YouTube.
</details>

<details>
<summary><b>Why is it faster than my browser?</b></summary>
<br>
Your browser usually downloads a file in one long piece. AvaDM asks the server for several pieces at once (five by default) and puts them back together. Some servers don't allow this; AvaDM then simply downloads the file the normal way.
</details>

<details>
<summary><b>Can I pause and finish later?</b></summary>
<br>
Yes, as long as the website supports it (most do). AvaDM tells you when you add the link. Paused and interrupted downloads stay in your list, even after a restart, and continue from where they stopped.
</details>

<details>
<summary><b>Will an update erase my downloads or settings?</b></summary>
<br>
No. Your download list and settings are kept separately from the app, so updating, or even reinstalling, leaves them in place.
</details>

<details>
<summary><b>Where do my files go?</b></summary>
<br>
To your Downloads folder unless you choose another one. You can change the default in <b>Settings > Downloads</b>, or pick a folder for each download as you add it.
</details>

<br>

## Getting help

- **Something isn't working?** [Open an issue](https://github.com/AvaDM-org/AvaDM/issues/new) and describe what happened. If AvaDM crashed, it fills most of this in for you.
- **Have an idea?** Suggestions are welcome as [issues](https://github.com/AvaDM-org/AvaDM/issues) too.
- **Asked for a log file?** Open **Settings > Storage** and click *Open folder* next to **Log folder**.

## Contributing

AvaDM is built in the open and contributions are welcome, from bug reports and ideas to code. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to set up the project and send a change.

## License

AvaDM is free software, released under the [GNU General Public License v3.0](LICENSE).

<br>

<p align="center">
  <img src="src/AvaDM.UI/Assets/avadm-logo-64.png" width="40" alt=""><br>
  <sub>Made with <a href="https://avaloniaui.net">Avalonia</a> and <a href="https://dotnet.microsoft.com">.NET</a></sub>
</p>
