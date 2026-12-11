# Changelog

All notable changes to Valet. This project uses simple `0.x.y` versioning; releases live on
[GitHub Releases](https://github.com/yogiee/valet/releases).

## [0.2.0] — unreleased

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

> **Release note:** the GitHub release body for 0.2.0 must include the installer's SHA256 (e.g. a
> line `SHA256: <hash>`) — the auto-updater verifies the download against it.

## Earlier releases

See [GitHub Releases](https://github.com/yogiee/valet/releases) for v0.1.0 – v0.1.8 (HTTP server,
toasts, Kodi lifecycle, focus management, volume OSD, auto-update).
