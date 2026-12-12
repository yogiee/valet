<p align="center">
  <img src="assets/valet-coin-256.png" width="160" alt="Valet" />
</p>

<h1 align="center">Valet</h1>

<p align="center">
  A focused Windows 11 tray companion for HTPCs — launches Kodi and keeps it in front, hands off to Steam Big Picture, answers Home Assistant on the LAN, and surfaces HA toasts and AVR volume on the TV.
</p>

<p align="center">
  <a href="https://github.com/yogiee/valet/releases"><img alt="Release" src="https://img.shields.io/github/v/release/yogiee/valet?include_prereleases&sort=semver" /></a>
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-MIT-blue" /></a>
  <img alt="Windows 11" src="https://img.shields.io/badge/Windows-11-0078d4" />
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512bd4" />
</p>

---

## What it does

Valet runs as a single tray icon, consolidating three responsibilities that previously needed three separate tools — and adding a couple the old ones never had:

- **Kodi launcher.** Launches Kodi at logon (with optional boot delay), shuts it down cleanly before the system suspends, relaunches it on resume (with optional wake delay). Detects **Steam Big Picture** appearing on screen and gracefully closes Kodi to free GPU/RAM; relaunches Kodi when Big Picture exits. Shutdown is graceful in three stages — `Application.Quit` over JSON-RPC (so Kodi flushes its library DB), then `WM_CLOSE`, then kill.
- **Focus management.** Kodi is brought to the foreground after launch, after wake-from-sleep, and after a game exits — so a windowed-fullscreen Kodi never ends up stuck behind the taskbar with the remote unresponsive. See [Kodi display mode](#kodi-display-mode-important-for-the-osd).
- **Remote power + status server.** A small HTTP server on port `5009` (LAN only, token-guarded) exposes `/sleep`, `/sleep/cancel`, `/status`, `/version`, `/notify`, `/volume`, `/launch` (`/launch/kodi`, `/launch/steam`), and `/focus` (`/focus/kodi`, `/focus/steam`). Root `/` is a token-free health check — *safe* by default, unlike its predecessor.
- **Toast pass-through.** `POST /notify` from HA renders as a Windows Toast in the Action Center — visible regardless of which app is currently foreground.
- **AVR Volume OSD** — transparent click-through overlay rendering AVR volume changes pushed by HA, working over windowed-fullscreen Kodi and borderless games. Position / scale / timeout configurable. (See [Kodi display mode](#kodi-display-mode-important-for-the-osd) — exclusive fullscreen can't be drawn over.)
- **Fluent settings window.** A native Windows 11 settings UI (Mica, left-hand navigation) with pages for **General** (Kodi/Steam paths, launch-at-logon, game handoff, startup timing), **Server**, **On-screen display**, **Updates**, and **About**. Every knob is editable here — no hand-editing `config.json` — and changes apply as you make them.

## Install

1. Download the latest `Valet-Setup-x.y.z.exe` from [Releases](https://github.com/yogiee/valet/releases).
2. Run as administrator. The installer registers a logon task (highest privileges), opens an inbound firewall rule for TCP 5009 (Private profile, LAN only), and reserves the HTTP URL ACL.
3. Right-click the **Valet** tray icon → **Settings…** to point at your `kodi.exe` and `steam.exe`, and adjust the allowed CIDR for your LAN.
4. Set Kodi's display mode to **Full screen window** — see [Kodi display mode](#kodi-display-mode-important-for-the-osd) for why this matters.

Valet keeps itself up to date from GitHub Releases — installing unattended once the box is idle. See [Auto-update](#auto-update) to change or disable that.

## HTTP API

All state-changing routes need the token — either an `X-Auth-Token` header or a `/<token>/<action>`
path prefix — and are restricted to `allowedCidr` (default `192.168.69.0/24`).

| Method | Path | Auth | Does |
|---|---|---|---|
| GET | `/` | none | Health check. Read-only by design — never triggers an action |
| GET | `/status` | none | Lifecycle state, Kodi activity, foreground app (see below) |
| GET | `/version` | none | Running build |
| POST/GET | `/sleep` (alias `/suspend`) | token | Close Kodi cleanly, then suspend. `?delay=N` for a countdown |
| POST | `/sleep/cancel` | token | Cancel a pending delayed sleep |
| POST | `/notify` | token | Render a Windows Toast |
| POST | `/volume` | token | Show the volume OSD |
| POST/GET | `/launch` · `/launch/kodi` | token | Switch to Kodi: quits Steam if Big Picture is up (otherwise just minimizes the Steam client), then launches + focuses Kodi. `409 game_running` while a Steam game is running (with a speakable `message`); `409 not_configured` if no `kodi.exe` is set/found |
| POST/GET | `/launch/steam` | token | Launch Steam Big Picture. `409 not_configured` if no `steam.exe` is set/found |
| POST/GET | `/focus` | token | Focus the active surface — Big Picture while gaming, else Kodi |
| POST/GET | `/focus/kodi` | token | Bring Kodi to the foreground. `409 not_running` if it isn't up |
| POST/GET | `/focus/steam` | token | Bring Steam Big Picture to the foreground. `409 not_running` if it isn't up |

`/suspend` exists so the pre-Valet Home Assistant wiring keeps working unchanged. `/focuskodi` is kept as a deprecated alias for `/focus/kodi` for the same reason.

## Home Assistant wiring

Drop these into your HA config and reference the secret `valet_token` (copy it from **Settings → Server → Auth token**):

```yaml
rest_command:
  htpc_sleep:
    url: "http://igomedia.local:5009/sleep"      # /suspend also works as alias
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  htpc_notify:
    url: "http://igomedia.local:5009/notify"
    method: POST
    content_type: "application/json"
    headers:
      X-Auth-Token: !secret valet_token
    # 'image' (http/https/file://) is optional. 'imagePlacement' picks how it renders:
    #   hero   — banner in the pop-up, cropped to ~2:1 (best for 16:9 snapshots)
    #   logo   — small circular icon on the side (best for square app icons)
    #   inline — full image, only visible in the Notifications Center expanded view (default)
    # Built with to_json so quotes in the text can't break the JSON, and 'image' is left out
    # entirely when the caller doesn't pass one (rather than being sent as the string "None").
    payload: >-
      {% if image is defined and image %}
      {{ {"title": title, "body": message | default(""), "icon": "info", "image": image, "imagePlacement": "hero"} | to_json }}
      {% else %}
      {{ {"title": title, "body": message | default(""), "icon": "info"} | to_json }}
      {% endif %}

  # Bring Kodi to the front — bind to a remote button so you never need the keyboard.
  htpc_focus_kodi:
    url: "http://igomedia.local:5009/focus/kodi"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  # Launch apps on demand — bind to dashboard buttons or remote keys. (new in 0.2.0)
  # launch/kodi quits Steam if Big Picture is up; refused (409 game_running, with a speakable
  # 'message') while a game is running. (0.2.1)
  htpc_launch_kodi:
    url: "http://igomedia.local:5009/launch/kodi"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  htpc_launch_steam:                                    # Steam Big Picture
    url: "http://igomedia.local:5009/launch/steam"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  # Focus whatever should be on screen — Big Picture while gaming, else Kodi. (new in 0.2.0)
  htpc_focus:
    url: "http://igomedia.local:5009/focus"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  htpc_focus_steam:
    url: "http://igomedia.local:5009/focus/steam"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token

  # Volume OSD — driven by an HA automation on the AVR. RX-V685 example:
  htpc_volume_osd:
    url: "http://igomedia.local:5009/volume"
    method: POST
    headers:
      X-Auth-Token: !secret valet_token
    content_type: "application/json"
    payload: >-
      {% set v = state_attr('media_player.rx_v685','volume_level') | float(0) %}
      {% set disp = ((v * 161) | round(0) | int) * 0.5 %}
      {% set bar = [100, (disp / 75.5 * 100) | round(0) | int] | min %}
      {% set muted = state_attr('media_player.rx_v685','is_volume_muted') %}
      {% set label = 'Mute' if (muted or disp <= 0) else ('MAX' if disp >= 80.5 else '%.1f'|format(disp)) %}
      {"level": {{ bar }}, "label": "{{ label }}", "muted": {{ (muted or disp <= 0)|lower }} }

automation:
  # Fires the OSD whenever the AVR volume changes — but only when HTPC is the active source.
  - alias: "HTPC — AVR Volume OSD"
    triggers:
      - trigger: state
        entity_id: media_player.rx_v685
        attribute: volume_level
    conditions:
      - condition: state
        entity_id: media_player.rx_v685
        attribute: source
        state: "AV1"
    actions:
      - action: rest_command.htpc_volume_osd

binary_sensor:
  - platform: rest
    name: HTPC Online
    resource: "http://igomedia.local:5009/"
    value_template: "{{ value_json.online }}"
    scan_interval: 30
    timeout: 3

sensor:
  - platform: rest
    name: HTPC Activity
    resource: "http://igomedia.local:5009/status"
    value_template: "{{ value_json.activity }}"
    json_attributes_path: "$"
    json_attributes: ["state", "kodiRunning", "foreground", "activityDetail"]
    scan_interval: 15

# A friendly one-line "now showing" for the dashboard, derived from the sensor above.
# state = the title (movie/show/track or game name); attribute 'kind' = media | game | none.
template:
  - sensor:
      - name: HTPC Now Showing
        icon: mdi:television-play
        state: >-
          {% set a = states('sensor.htpc_activity') %}
          {% set d = state_attr('sensor.htpc_activity', 'activityDetail') %}
          {% if a in ['playing_video', 'playing_audio'] and d %}{{ d.title }}
          {% elif a == 'gaming' and d and d.title %}{{ d.title }}
          {% elif a == 'gaming' %}Steam Big Picture
          {% elif a == 'idle' %}Idle
          {% else %}{{ a }}{% endif %}
        attributes:
          kind: >-
            {% set a = states('sensor.htpc_activity') %}
            {% if a == 'gaming' %}game
            {% elif a in ['playing_video', 'playing_audio'] %}media
            {% else %}none{% endif %}
```

`/status` returns:

```json
{
  "app": "Valet", "online": true,
  "state": "media",                       // media | gaming | booting
  "kodiRunning": true,
  "activity": "playing_video",            // idle | playing_video | playing_audio | gaming | unknown
  "activityDetail": { "title": "...", "type": "movie", "source": "kodi" },
  "foreground": "kodi",                   // kodi | steam | desktop | other
  "uptimeSec": 12873,
  "sleepPendingSec": null,                // seconds left on a delayed /sleep, else null
  "lastVolume": { "level": 42, "label": "-38.5", "muted": false }
}
```

`activity` other than `gaming` is pulled from Kodi's JSON-RPC (`http://localhost:8080/jsonrpc`) — enable it in **Kodi → Settings → Services → Control → "Allow remote control via HTTP"**. While gaming, `activityDetail` carries the Steam title instead (name resolved from Steam's public store API):

```json
"state": "gaming",
"activity": "gaming",
"activityDetail": { "title": "Hades", "type": "game", "source": "steam", "appId": 1145360 }
```

Big Picture open with no game running yet reports `state`/`activity` = `gaming` with `activityDetail: null`. Each `activityDetail` includes a `source` (`kodi` or `steam`), so a dashboard can label where the title came from.

## Kodi display mode (important for the OSD)

**Set Kodi to "Full screen window", not "Full screen"** — *Settings → System → Display → Display mode*.

Kodi's true full-screen mode takes exclusive control of the display via DXGI, and no ordinary
window — including Valet's overlay — can composite on top of it. Windowed-fullscreen looks
identical, costs nothing on modern hardware, and makes the volume OSD work 100% of the time
instead of intermittently.

Valet's focus management (below) exists to make that mode behave like true fullscreen: Kodi is
brought to the foreground after launch, after wake, and after a game exits, so the window never
sits behind the taskbar.

| Trigger | Behavior |
|---|---|
| Kodi launch | Waits for Kodi's window to actually appear, then focuses it |
| Wake from sleep | Forces MEDIA state and re-focuses Kodi, retrying for `focusRetrySec` |
| Big Picture opens | Closes Kodi cleanly, then focuses Big Picture |
| Big Picture exits | After a short grace period (so it survives the Big Picture window vanishing while you jump between games), minimizes the Steam client, relaunches Kodi, focuses it |
| `POST /focus/kodi` | Focuses Kodi on demand — handy to bind to a remote button |
| Tray → *Focus Kodi* | Same, manually |

Focus knobs in `config.json`:

| Key | Default | Notes |
|---|---|---|
| `focusRetrySec` | `10` | How long to keep retrying a foreground steal before giving up |
| `kodiWindowWaitSec` | `20` | How long to wait for Kodi's window after launch |
| `minimizeSteamOnGameExit` | `true` | Minimize the desktop Steam client when returning to MEDIA |
| `gamingExitGraceSec` | `3` | Seconds to wait after Big Picture closes before relaunching Kodi (clamped 3–10). Rides out the window briefly vanishing between games |

## Auto-update

Valet checks GitHub Releases on startup (after a 30s settle) and every `autoUpdateIntervalHours`
after that. The download is verified against a SHA256 published in the release body, installed with
the Inno installer in silent mode, and Valet relaunches itself.

| `autoUpdateMode` | Behavior |
|---|---|
| `auto` *(default)* | Downloads and installs unattended, once the box is idle |
| `notify` | Toasts when a new version exists; you install from Settings → Updates |
| `disabled` | No background checks. The manual "Check for updates now" button still works |

| Key | Default | Notes |
|---|---|---|
| `autoUpdateMode` | `"auto"` | See table above |
| `autoUpdateIntervalHours` | `24` | Clamped to 1–168 |
| `autoUpdateChannel` | `"stable"` | `beta` also picks up pre-releases |

**Installs are deferred while the box is in use.** Applying an update means closing Kodi and
restarting Valet, which is unacceptable 40 minutes into a film — so `auto` mode holds back whenever
a game is running or Kodi is playing video/audio, retrying every 15 minutes until the box is idle.
If Kodi's JSON-RPC doesn't answer, Valet assumes it's in use and defers rather than guessing.

Under the Task Scheduler logon task Valet is already elevated, so the silent install runs without a
UAC prompt. Launched by hand it isn't, and Windows will ask you to approve one.

## Volume OSD tuning

The OSD knobs are editable in **Settings → On-screen display** (with a live preview button), or directly in `%APPDATA%\Valet\config.json`:

| Key | Default | Notes |
|---|---|---|
| `osdEnabled` | `true` | Set `false` to disable the overlay entirely |
| `osdPosition` | `"bottom-right"` | One of `top-center`, `bottom-center`, `top-right`, `bottom-right` |
| `osdTimeoutMs` | `2000` | Idle time before fade-out begins |
| `osdScale` | `1.0` | Multiplier for window dimensions (0.5 – 3.0) |

The OSD strips a trailing `dB` / ` dB` suffix from the `label` field so HA can keep sending the raw RX-V685 readout while the overlay displays just the number.

## Build from source

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download), [Inno Setup 6](https://jrsoftware.org/isinfo.php) (for packaging the installer).

```powershell
# from the repo root
.\build.ps1
```

Output:
- `src\Valet\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\Valet.exe` — self-contained single-file (~81 MB)
- `dist\Valet-Setup-<version>.exe` — installer, if Inno Setup is present

Architecture, module specs, HTTP API, and configuration schema live in [`DESIGN.md`](DESIGN.md).

## Credits

Valet's scope and behavior are informed by two older tools whose ideas it inherits — sincere thanks to both authors:

- **[KodiLauncher](https://github.com/baijuxavior/KodiLauncher)** by Baiju Xavior — the original Kodi launch / wake-relaunch / close-on-sleep / Steam handoff pattern. Valet drops the Win7/8 cruft (shell replacement, Confluence-skin hooks, iMON IR support, watchdog) and replaces the manual game-handoff trigger with passive Big Picture detection, but the lifecycle DNA is from here.
- **[remote-shutdown-pc](https://github.com/karpach/remote-shutdown-pc)** by Karpach — the HTTP-server-for-power-actions pattern. Valet fixes the headline complaint (root `/` triggers shutdown instead of being a health check), trims the action list to just sleep, and replaces the modal abort dialog with a tray-balloon countdown.

## License

[MIT](LICENSE) © 2026 Yogi Gharat
