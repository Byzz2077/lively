# About this fork

This is Lively Wallpaper with a few additions for web wallpapers that need what Wallpaper Engine offers
(made for Kinetic Lyrics). Everything else is upstream Lively, kept up to date with
[rocksdanister/lively](https://github.com/rocksdanister/lively).

All additions are opt-in, so existing wallpapers behave exactly as in upstream Lively.
Note that a wallpaper using the new `LivelyInfo.json` arguments will not start in upstream Lively,
because it rejects arguments it doesn't know.

## Additions

### Playback timeline: `livelyPlaybackTimeline(json)`

Sent to any web wallpaper that uses `--system-nowplaying` and defines the function (it is only called when the
page defines it). Fired on play / pause / seek / track change, on wallpaper resume, and when a re-read every
2 s finds the position drifted from what was last sent.

```js
function livelyPlaybackTimeline(data) {
  const t = JSON.parse(data);
  // t.Title, t.Artist           track the timeline belongs to
  // t.PlaybackState             "Playing", "Paused", "Stopped", "Changing", "Opened", "Closed", "Unknown"
  // t.Position                  seconds, valid at t.PositionSetTime
  // t.PositionSetTime           unix ms
  // t.Duration                  seconds (0 = unknown)
  // t.PlaybackRate              1 = normal speed
  // t.Timestamp                 unix ms when Lively read the values
  const live = t.PlaybackState === "Playing"
    ? t.Position + (Date.now() - t.PositionSetTime) / 1000 * t.PlaybackRate
    : t.Position;
}
```

Source: `NpsmNowPlayingService` (same Windows media session as `livelyCurrentTrack`).

### Audio spectrum: `--audio-spectrum` → `livelyAudioSpectrum(array)`

For `webaudio` wallpapers. Instead of `livelyAudioListener`, the page gets 128 values in Wallpaper Engine's
layout: 64 log-spaced bands (30 Hz – 16 kHz) for the left channel, then 64 for the right, low to high,
about 60 times a second. 2048-point FFT with a Hann window per channel.

### Wallpaper storage: `--storage <name>` → `window.livelyStorage`

Lively normally runs web wallpapers in a temporary browser profile (unless "disk cache" is on in its settings),
so `localStorage` and IndexedDB start empty every time the wallpaper starts. With this option (local wallpapers,
WebView2 player) the page can keep files in `%LocalAppData%\Lively Wallpaper\WallpaperStorage\<name>\`.

- Before the page's scripts run: `window.livelyStorage = { name, preload }`, where `preload` holds every entry of
  the store named `preload` (up to 1 MB), so a page can restore settings synchronously.
- Requests through `chrome.webview.postMessage`, answers arrive as `message` events:

```js
// request  { kind: "lively-storage", id, op: "get" | "put" | "del", store, key, value: JSON text (put only) }
// answer   { kind: "lively-storage", id, ok, value: JSON text or null, error }
```

One file per entry, `<store>\<readable key>~<hash>.json` holding `{ key, saved, value }`. Store names: letters,
digits, `-`, `_`, `.`; values must be JSON, at most 4 MB. Requests run one at a time in the order sent.

### Cross-origin requests: `--cross-origin`

Starts the browser for that local wallpaper with web security off, so it can call web APIs that send no CORS
headers (as Wallpaper Engine allows). Only applies to local wallpapers. In the WebView2 player these wallpapers
use their own data folder (`<user data>\CrossOrigin`), so they can run next to normal ones.
Only give this to wallpapers you trust: the page can then read any website the browser can reach.

## Branches

- `kinetic-lyrics-api`: the additions on top of upstream's development branch (`core-separation`).
- `kinetic-lyrics-v2.2.1.0`: the same additions on top of the latest Lively release (v2.2.1.0). The player built
  from this branch drops into an installed Lively 2.2.1.0, so you don't have to build all of Lively.

## Trying it without building Lively

The additions only touch the web player, and Lively passes a wallpaper's arguments to the player as they are,
so replacing the player is enough:

1. Install Lively 2.2.1.0 with the installer from the GitHub releases page (the Microsoft Store version's files
   can't be replaced).
2. Download the `Lively.Player.WebView2-x64` artifact from the latest `Fork build check` run of the
   `kinetic-lyrics-v2.2.1.0` branch (Actions tab).
3. Close Lively (tray icon > Exit), back up `<install folder>\plugins\webview2` (by default
   `%LocalAppData%\Programs\Lively Wallpaper\plugins\webview2`), and copy the artifact's files over it.
4. Start Lively and add the wallpaper.

To undo, put the backup back. Updating Lively replaces the player with the stock one.

## Keeping up to date with upstream

```
git remote add upstream https://github.com/rocksdanister/lively.git   # once
git fetch upstream
git merge upstream/core-separation   # upstream default branch; conflicts, if any, are in the files listed above
```

The `Fork build check` workflow compiles the two web players on every push (enable Actions for the fork first).
