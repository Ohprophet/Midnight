# Midnight

**A Roblox launcher for Windows with a cooldown overlay, key display, auto clicker and multi-Roblox built in.**

Midnight installs and updates Roblox, the way Bloxstrap and Fishstrap do, and adds tools for combat games. It reads your moves' cooldowns straight off the screen and counts them down on an overlay. Everything is in one small `.exe` with nothing else to install.

> Not affiliated with or endorsed by Roblox Corporation.

---

## Features

### Launcher
- **Installs and updates Roblox itself.** It downloads straight from Roblox's servers, verifies every file, and updates in about 10 seconds.
- **Opens roblox.com games:** the website's Play button launches through Midnight. One switch turns it on or off and gives the previous launcher back.
- **Multi-Roblox:** keep as many Roblox windows open as you want, for alts or two games at once. **Open another Roblox** is one click.
- **Roblox Studio** button.
- **FPS cap and FastFlags.**
- **Start with Windows** (optional): starts quietly in the tray.
- **System tray:** closing the window keeps everything running. The tray menu has Play, Rejoin, your Roblox windows, and the overlay and announcer switches.

### Cooldown overlay
- **Reads the screen:** select the box where your game lists its cooldowns, and Midnight reads the move names and timers with Windows' built-in text recognition. It works in any game that shows its cooldowns as text.
- **Smooth, accurate countdowns** even when the game only shows whole seconds. One-off misreads are ignored.
- **Announcer:** says "Water Dragon ready" out loud when a move comes back.
- **Stays out of the way:** shows only moves on cooldown, at most 5 by default. Ready moves fade out, and it disappears when nothing is cooling down.
- **Per game:** each game remembers its own area, and only the Roblox window is ever read.

### Key display
- On-screen M1, M2 and any keys you choose, with clicks per second.
- Colours, size, roundness, spacing, border and opacity are all adjustable. It's draggable, and hides when you're idle.

### Auto clicker
- 1–50 clicks per second.
- **Toggle** mode, using a hotkey (F6 by default), or **Hold M1** mode, which clicks while you hold the left mouse button.
- Optionally clicks only while Roblox is the active window.

### Servers
- **Rejoin** the last server in one click.
- **Join links:** paste a game, private server or share link.
- **Server picker:** see a game's public servers with player counts and ping, then join the emptiest one or a specific one.
- **Disconnect alert:** a sound and popup when Roblox disconnects or crashes, with optional **auto-rejoin** and an optional Discord webhook message.

### Windows
- **Labels:** each Roblox window is named "Roblox 1 - game name".
- **Tile or stack** all Roblox windows with one click.
- **Low-resource mode:** Roblox windows you're not looking at get less CPU.
- **Mute background:** only the window you're in plays sound.
- **Screenshot key (F8)** saves just the Roblox window. **Clip key (F7)** saves the last 30 seconds with Windows' Game Bar.

### Graphics
- **Picks:** MSAA, texture quality, rendering mode (Direct3D 11/10, Vulkan, OpenGL), lighting technology (Voxel, ShadowMap, Future) and render resolution.
- **Strip visuals for max FPS:** gray sky, no grass, lowest render quality, no shadows, no post-processing.
- **Shows what's changed:** current settings and a flag count, with one switch to turn it all off.

### Avatar
- **Multiple hairs:** paste hair links, and Midnight checks each one really is a hair. It copies the IDs and opens Roblox's avatar editor so you can equip them together. It never needs your Roblox login.

### More
- **Per-game profiles:** auto clicker speed and mode, keys and overlay positions switch automatically with the game you're in.
- **Discord status:** game name, icon, time played, and an optional Join button.
- **Mods folder:** custom sounds, cursors, fonts and textures, reapplied after every Roblox update.
- **Stats:** time played per game, most used moves, average and top CPS.
- **Themes:** six presets, including a light theme, or pick your own colours for the menu and overlay.

---

## Getting started

1. Download `Midnight.exe` from the [Releases](../../releases) page and put it in a folder of its own, for example `Desktop\Midnight`.
2. Run it. Windows may show **"Windows protected your PC"**, because the app isn't code-signed: click **More info**, then **Run anyway**.
3. Press **Play Roblox**. The first launch downloads Roblox, which takes about 10 seconds.
4. For cooldowns: join your game, open **Cooldown area**, press **Select area**, and drag a box around the game's cooldown list.

**Requirements:** Windows 10 or 11 (64-bit). Everything else it needs is already part of Windows.

### Discord status setup
Discord only shows a status for a registered app, so:
1. Create an application at [discord.com/developers/applications](https://discord.com/developers/applications). Name it what you want shown, for example "Roblox".
2. Copy its **Application ID** into **Launcher → Discord status**.

---

## Building from source

There's nothing to install: it compiles with the C# compiler that comes with Windows.

```bat
build.bat
```

This produces `Midnight.exe` from `Midnight.cs` and `Extras.cs` (C# 5, .NET Framework 4.x, WinForms).

Checks:

```bat
Midnight.exe --selftest
```

This runs the built-in tests: cooldown parsing, log parsing, link checks, mods, profiles, stats and settings.

```bat
Midnight.exe --shots <folder>
```

This saves every page as an image without opening any windows.

---

## Privacy and safety

- **No telemetry.** Midnight only connects to Roblox's own servers: downloads, game names and icons, and server lists. It also connects to Discord, but only if you turn on the Discord status or add a webhook.
- **Stays on your PC:** settings and stats are stored in `%LOCALAPPDATA%\Midnight`.
- **No keylogging:** the keyboard and mouse hooks only check the keys you've set, for the hotkeys and key display. Nothing you type is stored.
- **Login data never leaves your PC:** Midnight reads Roblox's log files to know which game and server you're in. Those logs contain login data, and Midnight never sends or saves any of it.
- **Downloads:** HTTPS only, including after redirects, and every Roblox file is checked against Roblox's own list before it's used.
- **Mods are assets only:** sounds, images, fonts and models inside Roblox's content folders. Programs, DLLs and scripts in a mod pack are blocked, so a mod from a stranger can't put code into Roblox.
- **No login handling:** Midnight never asks for or stores your Roblox login or cookie, including for the hair helper.
- **Secrets encrypted:** the Discord webhook is stored encrypted with Windows' own protection, readable only by your Windows account.
- **Safe FastFlags:** custom flags must be plain names with plain values, and restoring a previous launcher only accepts a real program.
- **Real Discord only:** Discord status only talks to the actual Discord app. Webhook messages can't ping @everyone.
- **No DLL planting:** Windows libraries load only from System32, so a fake DLL dropped next to `Midnight.exe` (for example in Downloads) isn't used.
- **Website links:** links from websites are checked before they reach Roblox, so a crafted link can't pass extra options to it.
- **No game memory access:** Midnight doesn't inject into Roblox or read its memory. It only sends normal clicks and reads the screen.

**Game rules:** auto clickers and AFK automation are against the rules in some Roblox games. Check the rules of the games you play. You're responsible for how you use it.

---

## FAQ

**The website's Play button opens Bloxstrap again.**
Bloxstrap re-registers itself when it runs. Turn on **Open website games with Midnight** on the Launcher page again.

**Multi-Roblox says Roblox is already open.**
Midnight needs to start before the first Roblox window opens. Close every Roblox window, or turn on **Start with Windows** so Midnight is always first.

**The overlay reads nothing.**
The game has to show its cooldowns as text, names and timers. Icon-only hotbars can't be read. Check what Midnight sees in **Cooldown area → What Midnight reads**.

**The server picker shows no servers.**
Some games only have 1-player lobby servers on their start place, and those are always full.
