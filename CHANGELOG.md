# Changelog

All notable changes to Valet. This project uses simple `0.x.y` versioning; releases live on
[GitHub Releases](https://github.com/yogiee/valet/releases).

## [0.2.1] — 2026-12-12

A clean way back from Steam to Kodi, plus documentation fixes.

### Added
- **Clean Steam → Kodi switch.** `/launch/kodi` (and the tray's **Launch Kodi**) now gets Steam out
  of the way first — the mirror of how Kodi steps aside for Steam. If Big Picture is up with no game
  running, Valet quits Steam (just as you would by hand) and switches straight to Kodi (no
  game-exit grace wait). If only the desktop Steam client is open, it's minimized and left running.
- **Never interrupts a game.** While a Steam game is running, launching Kodi is refused with
  `409 game_running` plus the game's name and a message suitable for reading aloud (the tray shows
  it as a notification).

### Documentation
- README Home Assistant examples use the current automation syntax (`triggers:` / `actions:`).
- The `htpc_notify` example no longer sends `"image": "None"` when no image is given, and builds
  its JSON safely with `to_json`.
- Design doc refreshed: status, tray menu, project layout, and which endpoints need the token.

## [0.2.0] — 2026-12-12

Biggest batch since the OSD landed: a brand-new settings experience, a real fix for the Steam
Big Picture handoff, and new HTTP endpoints for launching and focusing apps.

### Added
- **Fluent settings window.** The settings UI is rebuilt as a native Windows 11 Fluent window
  (Mica backdrop, left-hand navigation) with pages for **General**, **Server**, **On-screen
  display**, **Updates**, and **About**. Settings apply as you change them — no Save button, no
  hand-editing `config.json`.
- **OSD settings in the UI.** Enable/disable, position, timeout and scale for the volume overlay
  are now editable under **On-screen display**, with a **live preview** button.
- **More knobs surfaced.** Launch-at-logon, Kodi HTTP credentials, "minimize Steam when a game
  exits", and the startup/focus timings that were previously JSON-only are now in the UI.
- **HTTP: `/launch`.** `/launch` (and `/launch/kodi`) launches and focuses Kodi; `/launch/steam`
  launches Steam Big Picture. Clean `409 not_configured` if the app's executable isn't set/found.
- **HTTP: `/focus`.** `/focus` focuses whatever should be on screen (Big Picture while gaming,
  otherwise Kodi); `/focus/kodi` and `/focus/steam` are explicit. Clean `409 not_running` when the
  target isn't up.
- **Configurable game-exit grace.** New `gamingExitGraceSec` (default 3, range 3–10, in Settings →
  General) controls how long Valet waits after Big Picture closes before relaunching Kodi.

### Fixed
- **Steam Big Picture is detected reliably again.** Modern Steam renders Big Picture from
  `steamwebhelper.exe`, not `steam.exe`, so Valet never saw it and relaunched Kodi the instant a
  game exited — even with Big Picture still on screen. Valet now recognises Big Picture under either
  process, and a short grace period rides out the window briefly vanishing as you move between
  games. (When Big Picture can't be found while Steam is running, Valet logs every Steam window to
  help diagnose unusual setups.)

### Changed
- `/focuskodi` is now a **deprecated alias** for `/focus/kodi` — existing Home Assistant wiring
  keeps working, but prefer `/focus/kodi` going forward.
- The settings "Auto Update" tab is now the **Updates** page.
## Earlier releases

See [GitHub Releases](https://github.com/yogiee/valet/releases) for v0.1.0 – v0.1.8 (HTTP server,
toasts, Kodi lifecycle, focus management, volume OSD, auto-update).
