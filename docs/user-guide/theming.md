# Dynamic Theming & Visuals

Cantus features a dynamic theming engine that bridges the visual mood of your music with the lyric display.

---

## Dynamic Album Art Palette Extraction

When a new track starts playing with the **Dynamic Palette** theme, Cantus downloads the album artwork directly in the client and extracts a harmonized color palette from its pixels:

```mermaid
flowchart TD
    Art[Spotify Album Artwork] --> Fetch[AlbumArtColorService Fetch + Decode]
    Fetch --> Quantize[ColorQuantizer Median-Cut Quantization]
    Quantize --> Swatches[Dominant Color Swatches]
    Swatches --> Primary[Vibrant Primary Accent]
    Swatches --> Secondary[Hue-Separated Secondary Accent]
    Secondary --> Karaoke[Karaoke Line-Progress Underline]
    Swatches --> Background[Hue-Matched Dark Background]
    Primary --> ActiveLyric[Active Lyric Glow and Accents]
    Art --> Backdrop[Full-Screen Artwork Backdrop Behind Darkening Scrim]
    Fetch --> Blur[Optional Blurred Backdrop]
```

### Color Extraction Principles

1. **Median-Cut Quantization**: The artwork is downsampled and quantized into up to eight dominant color swatches. Near-black, near-white, and transparent pixels are excluded so letterboxing and vignettes do not skew the palette.
2. **Vibrancy-Weighted Accent Selection**: The primary accent is the swatch with the best combination of saturation, population, and mid-range lightness. The secondary accent prefers a swatch at least 30 degrees away in hue; grayscale artwork keeps its neutral character instead of being forced into artificial color.
3. **Legibility Clamping**: Accent saturation and lightness are clamped into ranges that keep lyrics crisp against the hue-matched dark background, regardless of how dark or washed out the artwork is.
4. **Ambient Artwork Backdrop**: The full-resolution album cover fills the entire viewport behind a darkening scrim (center-cropped to fit), so different albums produce visibly different backdrops. The lyrics sit straight on this backdrop with no panel behind them, so the scrim is dark enough to keep them readable even on a bright cover. With **Blur album background** on, a softly blurred copy replaces the sharp cover (see [Post-Processing Effects](#post-processing-effects)).
5. **Instant Fallback**: A metadata-derived placeholder palette is applied immediately while extraction runs, and remains active if the artwork cannot be fetched (for example, when offline). The palettes of the last 16 artworks are cached in memory, so revisiting a recent track re-themes instantly.

---

## Available Theme Modes

Pick a theme from either dropdown:

- **Header bar:** the **Theme** button (a palette icon with a small arrow on tablet layouts) opens a menu that lists every theme, with a check next to the active one. On small screens the same list is under **Theme** in the overflow menu.
- **Sync & Info tab (mobile):** the **Color theme** section has a dropdown of all themes.

<kbd>T</kbd> still moves to the next theme in list order: Dynamic Palette, Midnight Violet, Emerald Synth, Cyberpunk Sunset, Nordic Slate, OLED Monochrome, Solarized Dark, then back to Dynamic Palette. Every change shows a short toast with the theme name. The theme choice is saved per device, so the next launch opens on it. A device that has never chosen a theme starts on Dynamic Palette.

| Theme Mode | Description | Ideal Use Case |
| :--- | :--- | :--- |
| **Dynamic Palette (Default)** | Adapts colors, glow, and text highlights to match the current album artwork. | Daily listening, TV living room display, visualizers. |
| **Midnight Violet** | Deep indigo background with violet accents. | General use, low-light viewing. |
| **Emerald Synth** | Dark slate background with emerald green accents. | Night viewing, low eye strain. |
| **Cyberpunk Sunset** | Dark purple-tinted background with neon rose and amber accents. | High-energy visuals. |
| **Nordic Slate** | Deep slate-navy background with cyan and sky-blue accents. | Subtle, understated displays. |
| **OLED Monochrome** | True-black background with white accents. | OLED displays, burn-in avoidance. |
| **Solarized Dark** | Classic Solarized base tones with blue accents. | Long reading sessions. |

Every theme is dark, and the whole interface follows it: text boxes, menus, dropdowns, checkboxes, progress rings and dialogs (Find a song, Wrong lyrics?, Diagnostics) all switch colours with the theme, without a restart. Labels on accent-coloured buttons and the selected mobile tab turn dark when the accent is light (for example the white accent of OLED Monochrome). With Dynamic Palette, they use whichever of dark or white contrasts more with the album accent, so amber, orange and lime accents get dark labels.

---

## Post-Processing Effects

Optional effects you can combine freely. **Film grain**, **Blur album background** and **Seek bar VU meter** are on by default, **Vignette** and **Scanlines** are off. A device paired as a [Display](displays.md) starts with film grain off to save power on TVs and small boards, until you switch it on there.

| Effect | What it does | Applies to |
| :--- | :--- | :--- |
| **Film grain** | Faint animated noise, like old film. | Every theme and kiosk mode |
| **Vignette** | Darkens the window edges and leaves the centre clear. | Every theme and kiosk mode |
| **Scanlines** | Thin, static horizontal lines, like a CRT screen. | Every theme and kiosk mode |
| **Blur album background** | Shows a soft, blurred version of the album cover behind the lyrics instead of the sharp one, with a slightly lighter scrim. | The **Dynamic Palette** theme only |
| **Seek bar VU meter** | A smooth, mirrored waveform around the seek bar, low to high frequency from left to right across the part of the track that has played. Each frequency fades in only while it is active, and one that hits full level turns the theme's secondary accent colour for half a second, then fades back. | The track card and the kiosk bar |

- Toggle them in the theme menu, below the list of themes (on small screens: overflow menu, **Theme**), or with the checkboxes under **Effects** in the **Color theme** section on the mobile **Sync & Info** tab.
- Each effect is saved per device (browser or desktop install), like the Karaoke toggle, and is not synced to other devices. Once you switch an effect on or off, your choice is kept even if the defaults change in a later release.
- **Blur album background** (labelled **Blur album background (Dynamic theme)** in the theme menu) can be switched on in any theme, but it only changes something in Dynamic Palette, the one theme with an album art backdrop. The sharp cover shows first and the blurred one replaces it a moment later. If the blur fails, the sharp cover stays.
- All effects are subtle, so lyrics stay readable. The grain animation stops while film grain is off.

### Seek Bar VU Meter

The meter only ever shows real audio: with no live source, or while the source hears nothing, the seek bar stays plain. It uses the theme's accent colour. A frequency that maxes out switches to the secondary accent colour for half a second, then fades back over another half second; maxing out again restarts the hold. It falls flat when playback pauses, and fades out while the pointer is over a seek bar you can click, so it is clear the bar is a control. **VU meter levels** (theme menu, or the picker under **Effects** on the mobile **Sync & Info** tab) picks where the levels come from. The first line of that submenu, and the text under the picker, says whether the meter is live right now.

| Levels | Real audio? | Where | Notes |
| :--- | :--- | :--- | :--- |
| **System audio** | Yes | Desktop app on Linux and Windows | The default there. Hears everything the default output plays, not just the player, and only when the music plays on this computer. Linux needs `parec` (PulseAudio or PipeWire) or `pw-record`. Re-pick it after switching outputs. |
| **Microphone** | Yes | Browser | Hears the room, so a display reacts to speakers playing Spotify anywhere nearby. Asks for microphone access. |
| **Tab or screen audio** | Yes | Browser (Chrome and Edge) | Pick a tab, or the whole screen on Windows and ChromeOS, and tick **Share audio**. Asks every time, so pick it again after a reload or after you stop sharing. |
| **Another device** | Yes | Everywhere, when connected to a server | Shows the levels of one of your desktop apps that is using **System audio**, relayed through your Cantus server. The browser default, since it asks for no permission. Works on Displays too. The bars stay plain until that desktop app is open and hears sound. |
| **None** | No | Everywhere | No bars: a plain seek bar. The only choice when nothing else is offered. |

- Spotify does not offer audio data to Cantus. To show real levels on a TV or phone, run the desktop app with **System audio** on the computer that plays the music and pick **Another device** on the screen, or use **Microphone** there.
- When a live source hears nothing (nothing playing, or the music plays elsewhere), the meter fades out until sound returns.
- Browsers only allow microphone and screen capture on HTTPS or `localhost`. Over plain HTTP on your network, only **None** and **Another device** are offered.
- Audio never leaves the device: it is analysed locally. Only while one of your devices uses **Another device** (for the meter or the [visualizer](#visualizer)) does a desktop app on **System audio** send its bar levels (48 numbers, about 21 to 25 times a second, about 5 KB/s) to your server, which passes them to your own devices and Displays and keeps nothing. If two desktop apps capture at once, the screens follow whichever started first.

### Visualizer

The lyrics stage can show a picture drawn from the music: by default on a track with no lyrics (**Instrumental** or **No Lyrics Found**) in place of the empty placeholder, and on any track with lyrics when you switch to it. It uses the theme's colours and follows theme changes.

- **It only moves with real audio.** Every shape comes from sound the level source hears at that moment. There is no idle animation and no simulated beat. When you pause, or the source hears nothing, the picture fades out and the placeholder returns within a few seconds.
- **Visualizer** (stage top bar) swaps what the stage shows. Tracks with lyrics and tracks without them each keep their own choice, so switching the visualizer on for a song leaves instrumentals as they were, and the other way round.

    | Track | Visualizer off | Visualizer on | Default |
    | :--- | :--- | :--- | :--- |
    | **With lyrics** | The lyrics, with Karaoke, Autoscroll and Static View | The visualizer. The lyric buttons are hidden. | Off |
    | **Without lyrics** | The placeholder | The visualizer | On |

- <kbd>V</kbd> does the same as the button and shows a toast: `Visualizer`, `Lyrics` or `Visualizer off`.
- On a track with lyrics the button only shows when this device can draw the visualizer and has an audio source to pick. Otherwise the lyrics stay.
- The **style** button next to it steps through the styles while the visualizer is on. Its label is the current style.
- The **gear** button next to the style button opens the **Visualizer quality settings** flyout (available in both normal and kiosk modes).
- A small caption at the bottom of the stage names the level source. On a track with lyrics it starts with the line being sung (the track title between lines, during instrumental breaks, or for unsynced lyrics), for example `Hold the line · System audio`. On a track without lyrics it starts with the placeholder title, for example `No Lyrics Found · System audio`.
- When the visualizer has nothing to draw on a track with lyrics, the stage shows the track title, *Lyrics are hidden while the visualizer is on.*, and the line from the table below. Switch back to see the lyrics; they re-centre on the line being sung.

| Style | What it draws |
| :--- | :--- |
| **Auto** (default) | Picks one of the three below per track, and moves to the next one on a drum hit once the music has changed character or played for a long stretch. A quiet track stays on one style. |
| **Vortex** | A ring of the spectrum around a core that pulses with the bass, with swirling trails. Kicks send rings outward. |
| **Prism** | An eight-fold kaleidoscope of arcs, bass in the middle and treble at the rim. |
| **Skyline** | Classic bars, bass on the left, with falling peak caps and rising trails. |

**Levels.** The visualizer listens to the same source as the [Seek Bar VU Meter](#seek-bar-vu-meter): the **VU meter levels** choice applies to both, and the table above says what each source hears. The two are otherwise independent: switching the seek bar meter off does not stop the visualizer.

- **System audio** hears everything this computer's default output plays, not just the player. A video or a call on the same output moves the picture too.
- On a TV, phone or [Display](displays.md), use **Another device**: run the desktop app with **System audio** on the computer that plays the music, signed in to the same Session.
- With **Another device** the picture updates about 21 times a second, which is a little less smooth than on the capturing computer.

**Quality & performance.** You can inspect and adjust rendering in three places, all kept in sync: the **gear** flyout next to the style button on the stage toolbar (normal and kiosk modes), the **Visualizer** section in **Mobile Settings** (**Sync & Info** tab), and **Theme -> Visualizer performance** in the header menu.

- **Hardware acceleration (On/Off):** Switches live between GPU rendering (OpenGL/Metal on desktop, WebGL2 in browsers) and CPU software rendering without restarting, and redraws immediately. If the desktop app is launched with `--gpu software` (or `CANTUS_GPU=software`), hardware OpenGL is disabled for that session, so the toggle is locked off and re-enabling GPU rendering requires restarting without that flag.
- **Quality:**

    | Preset | Resolution budget | Bloom passes | Trail depth | Peak detail |
    | :--- | :--- | :--- | :--- | :--- |
    | **Auto** (default) | Adapts automatically to hold smooth playback (paired Displays start one step lower) | Adapts with tier (up to 2 on GPU) | Adapts with tier | Enabled at High tier |
    | **High** | Full budget (up to ~4K desktop GPU, ~1080p browser GPU) | 2 passes on GPU (1 on desktop CPU, 0 in browser CPU) | Deepest (22 echoes on Vortex, 12 on Prism/Skyline) | On (4x GPU MSAA and peak-hold ticks) |
    | **Medium** | Balanced budget (up to ~1080p desktop GPU, ~720p browser GPU) | 1 pass on GPU (0 in CPU) | Medium (14 echoes on Vortex, 8 on Prism/Skyline) | Reduced |
    | **Low** | Lowest load (up to ~720p desktop GPU, smaller in browser/CPU) | Off (0 passes) | Shortest (8 echoes on Vortex, 5 on Prism/Skyline) | Off |

- **Frame rate:** `Auto` targets 60 fps on GPU and desktop software (30 fps on browser software) and steps down only if the device falls behind; `60 fps` and `30 fps` pin the cap; `Vsync` matches the display's refresh rate without an artificial frame cap.
- Startup flags (`--gpu`, `--visualizer-quality`, `--visualizer-fps`) override and lock their matching control for that run without overwriting your saved choice.

**When nothing is drawn**, the placeholder shows one line saying why:

| Line | Meaning | What to do |
| :--- | :--- | :--- |
| *Visualizer: no audio source picked.* | The level source is **None**. | Use **Choose audio source** under the line. |
| *Visualizer: no audio source on this device.* | This device offers no level source at all. | The visualizer cannot run here. |
| *Pick tab or screen audio to share audio with the visualizer.* | The browser needs a click before it can ask to share audio. | Use **Choose audio source** and pick it. |
| *... access was denied.* / *... is not available on this device.* / *... stopped. Pick it again to see the visualizer.* | The source could not start, or ended (for example you stopped sharing). | Use **Choose audio source** and pick a source. |
| *Visualizer: starting ...* | The source is starting. | Wait a moment. |
| *Visualizer: waiting for sound from ...* | The source runs but hears nothing. | Check that the music plays on this device's output, or near its microphone. Or use **Choose audio source** to pick another one. |
| *Visualizer: waiting for levels from another device.* | No desktop app is sending levels. | Open the desktop app with **System audio** on the computer that plays the music. Or use **Choose audio source** to pick a source on this device. |
| *Visualizer paused: this device is too slow.* | Drawing took too long even at the lowest quality. | Switch **Visualizer** off and on to try again, or leave it off on this device. |

- **Choose audio source** changes the same setting as **VU meter levels**, and is there even while the seek bar meter is switched off.
- In `Auto` mode, quality adapts to the device by itself: slower devices step down to a smaller, simpler picture and fewer frames. A paired Display starts one step lower than a signed-in device. Browser CPU fallback has no glow (bloom) pass.
- While paused nothing is drawn and no line is shown.

### Where settings are saved

The theme, effects, the two visualizer choices, style, hardware acceleration, quality preset, frame rate cap, Karaoke, auto-scroll and device latency are kept on the device, never on the server:

- **Web app:** in the browser's `localStorage` for the Cantus address you opened. A different browser, a private window, or a different server address or port starts with the defaults. Clearing the site's data resets them.
- **Desktop app:** in `Local.dat` inside the app data folder of your OS user (`~/.local/share/Cantus.Client/Settings/Local.dat` on Linux).

---

## Lyric Animation States

Each line of synchronized lyrics is in one of three visual states:

```mermaid
stateDiagram-v2
    [*] --> Upcoming: Track loaded
    Upcoming --> Active: Track time reaches line timestamp
    Active --> Passed: Next line becomes active
    Passed --> [*]: Song finished
```

- **Upcoming Lines**: 75% opacity, regular weight, in the theme's upcoming-lyric color.
- **Active Line**: 100% opacity, semibold, larger font, in the theme's active-lyric color, centered vertically in the viewport.
- **Passed Lines**: 45% opacity, regular weight, smaller font, scrolled up out of the center.

### Instrumental Breaks

When the gap from the active line to the next one is 8 seconds or more (or before the first line), and at least 3 seconds remain, Cantus shows a countdown such as `♪ Instrumental Interlude (12s) ♪` on the lyrics stage and the track card. It is hidden in static lyrics mode.
