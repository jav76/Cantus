# Playback & Display Modes

Cantus is engineered to deliver a seamless, distraction-free lyrics display across any screen format, from a secondary desktop monitor to a dedicated living room TV kiosk.

---

## Responsive Multi-Form-Factor Layouts

Cantus features a dynamic responsive layout engine that automatically and fluidly adapts to any screen size and aspect ratio:

```mermaid
flowchart TD
    Screen["Screen Size & Form Factor"] --> RLM["Responsive Layout Engine"]
    RLM --> Small["Small / Mobile (< 680px)"]
    RLM --> Medium["Medium / Tablet (680-1080px)"]
    RLM --> Large["Large / Desktop (>= 1080px)"]
    RLM --> TV["Fullscreen / TV 10-Foot (Kiosk Toggle)"]

    Small --> S_View["Compact Header + Lyrics/Track/Sync and Info Tabs + Mini Strip"]
    Medium --> M_View["Streamlined Dual-Column + 230px Album Art + Status Dot"]
    Large --> L_View["Expansive Dual-Column + 332px Track Card + Status Dot"]
    TV --> TV_View["Centered 10-Foot Karaoke Stage + Floating Bottom HUD Bar"]
```

### Form Factor Specifications

| Form Factor | Breakpoint | Header Mode | Track Card | Lyrics Stage | Navigation |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Small (Mobile)** | `< 680px` | Minimal + Overflow Flyout | Compact 56px thumbnail strip or dedicated tab | Touch-focused, 24px active line | 3-Tab Bottom Bar (Lyrics / Track / Sync & Info) |
| **Medium (Tablet)** | `680px - 1079px` | Status dot, alert chip + quick action icons | Side-by-side 290px rail with 230px artwork, in landscape and portrait | Balanced 32px active line | Dual-pane workspace |
| **Large (Desktop)** | `>= 1080px` | Status dot, alert chip + labelled actions | Expansive 380px card with 332px artwork | Grand 38px active line with smooth auto-scroll | Dual-column workspace |
| **Fullscreen (TV)** | Kiosk toggle (<kbd>K</kbd> / <kbd>F11</kbd>) | Hidden | Floating minimal 10-foot HUD | Centered 50px high-contrast karaoke lyrics | Keyboard / remote navigation |

### Narrow Windows

Inside each layout, controls shrink before they overflow:

- **Large header:** below 1200px the **Find Song** and **Theme** buttons become icon-only and the brand subtitle is hidden. A long account name on the account button is trimmed; hover it for the full name.
- **Track card:** the album art shrinks to fit the card. A long device name is trimmed; hover it for the full name.
- **Lyrics stage:** when the stage is narrower than 420px, the Karaoke, Autoscroll, Static/Live and Visualizer buttons become icon-only (hover for the tooltip). The theme toast shows at the top of the lyrics, not beside these buttons.
- **Phones under 380px:** the mobile tab bar stacks each icon above its label, and the now-playing strip drops its timestamp and offset column.
- **Kiosk mini bar:** long titles are trimmed. Below 700px the timestamp is hidden and **Exit Kiosk** becomes an icon, so it always stays on screen. Below 480px the album art is hidden and the seek bar moves to its own row under the title. Kiosk padding also shrinks on phone widths.
- **Diagnostics HUD:** drops its 420px minimum width on small screens.
- **Desktop app:** the window cannot be made smaller than 360 x 560.

On small layouts the header keeps only the brand, the connection dot, the account button (hidden on a paired Display) and an overflow menu (**≡**). The overflow menu holds **Find Song by Lyrics** (owners signed in with Spotify only), **Theme** (a submenu with every theme and the effect toggles), **Diagnostics HUD**, **Fullscreen Kiosk (F11)**, **Switch Mobile View** and **Log Out** (hidden on a paired Display). **Switch Mobile View** and <kbd>M</kbd> move between the **Lyrics**, **Track** and **Sync & Info** tabs, like the tab bar.

On a touch screen, swipe left or right across a tab to move to the next or previous tab. The swipe stops at the first and last tab. Scrolling up and down, dragging the seek bar or a slider, and slow drags never switch tabs.

### Auto-Hide the Track Card

On Medium and Large layouts, the pin tab at the top right of the track card switches it between **Pinned** and **Auto-hide**. Press <kbd>P</kbd> to do the same.

- **Pinned** (default): the card keeps its own column beside the lyrics.
- **Auto-hide**: the lyrics take the full width and the card shrinks to a thin grip at the left edge of the window.
    - **Mouse:** hover the left edge to slide the card out over the lyrics. It slides back shortly after the pointer leaves it.
    - **Touch:** tap the grip to open the card, and tap the lyrics to close it.
    - **Keyboard:** <kbd>Tab</kbd> to the grip to open the card, and press <kbd>Esc</kbd> to close it.
- The card stays out while a menu or dialog it opened is showing, while you drag a slider on it, or while keyboard focus is inside it.
- The choice is saved on each device, including a [paired Display](displays.md), and applies to both Medium and Large layouts. Small layouts and kiosk mode are not affected.

---

## Auto-Scrolling & Interactive Controls

Cantus combines automated karaoke-style tracking with full manual freedom:

### 1. Dynamic Auto-Centering
During playback, the lyrics stage dynamically scrolls to maintain the active singing line in the optical center of the display. Padding at the top and bottom of the container dynamically adjusts based on viewport height so the first and last lines can be centered comfortably.

### 2. Manual Scroll Detection & Free Browsing
If you want to read ahead or check previous lyrics:

- Simply scroll using your mouse wheel, trackpad gesture, or touchscreen drag.
- Cantus immediately detects user intervention and sets auto-scroll to **Paused**.
- The active line continues to highlight in time with the music, but the scroll position will not jump or fight against your scrolling.

### 3. Floating Resume Button & 3-Second Auto-Resume
When manual scrolling pauses the display:

- A floating **Resume Autoscroll** pill button appears at the bottom-center of the stage.
- If no scrolling interaction occurs for **3 seconds**, Cantus automatically resumes auto-scrolling with a smooth transition back to the currently active line.
- You can also tap the floating **Resume** button at any time to re-center immediately.
- Turn the **Autoscroll** toggle off (it then reads **Free Scroll**) to stop the lyrics following the music at all: nothing pauses and nothing resumes until you turn it back on.
- The **Static View** toggle shows the lyrics as plain text with no highlighting. It then reads **Live Synced**, which switches back.
- **Visualizer** swaps the lyrics for the audio [visualizer](theming.md#visualizer). While it is on, these three buttons are hidden and a **style** button (Auto, Vortex, Prism, Skyline) shows instead. On a track without lyrics only **Visualizer** and the style button show. Both also show in kiosk mode and on a paired Display, which keeps its own choice.

### 4. Karaoke Underline
With the **Karaoke** toggle on, an underline fills beneath the active line:

- **Word-timed lyrics**: the underline follows each word as it is sung, pauses during rests inside the line, and moves slowly through held notes.
- **Line-timed lyrics**: the underline fills evenly over the line's duration. It does not track individual words.

### 5. Playback Controls and Seeking
A signed-in owner can control Spotify from Cantus (Spotify Premium required):

- The track card has **Shuffle**, **Previous track**, **Play / Pause**, **Next track**, **Repeat** (off, context, track) and a **Volume** slider. The kiosk bar has previous, play/pause and next.
- Click or tap the progress bar to seek. Hovering it shows a scrub thumb and fades out the [VU meter](theming.md#seek-bar-vu-meter).
- Click or tap a synced lyric line to jump to it. This works in live mode only, and also resumes autoscroll.

A paired Display shows playback but cannot control it. If Spotify refuses a command, Cantus shows why, for example that Premium is required or that no device is active.

### 6. Fixing Wrong Lyrics
If a track shows the wrong lyrics, or none:

- Tap **Wrong lyrics?** on the track card. On a phone it is on the **Sync & Info** tab.
- Cantus lists the lyrics each provider has for the track, with the provider, title, artist, length, whether the lyrics are synced, plain or instrumental, and their first lines. Tap one to use it.
- **Re-fetch automatically** looks the track up again. **No lyrics** shows an empty lyrics view for the track.
- If you already picked lyrics for the track, the picker says so and offers **Use automatic lyrics** to undo it.
- Your choice applies to every screen showing the track, without a reload, and is kept until you change it.
- The button appears only while you are signed in and a track is playing. A [paired Display](displays.md) never shows it.

---

## Display Environments

### 1. Smart TV & Kiosk Display

To use Cantus as an ambient music visualizer on a TV or dedicated Raspberry Pi display:

1. Open your browser on the smart TV (or launch a Chromium kiosk on Raspberry Pi) to your Cantus URL: `http://<your-server-ip>:5000`.
2. [Pair the screen as a Display](displays.md) so it never holds your account. Signing in with Spotify on the TV itself only works at an `https://` address, because Spotify rejects sign-in from a plain `http://` LAN address.
3. Enter fullscreen mode (press <kbd>F11</kbd> or use the TV browser's fullscreen button).
4. Press <kbd>K</kbd> (or <kbd>F11</kbd> in the app) to switch into the 10-foot kiosk lyrics stage. Kiosk mode is an explicit toggle, so large monitors keep the full desktop controls unless you opt in; press <kbd>Esc</kbd> to exit.

!!! tip "Raspberry Pi & Kiosk Launch"
    If using a Raspberry Pi or wall tablet, launch Chromium in kiosk mode:
    ```bash
    chromium-browser --kiosk --noerrdialogs --disable-infobars http://cantus.local:5000
    ```

---

### 2. Pairing a Screen as a Display

A **Display** is a screen that shows your lyrics and playback without signing in to Spotify on it. It holds its own view-only Display token, so a shared TV never gets your account's full rights. Choose **Pair as display** on the screen and approve its code from a signed-in phone or computer.

See [Pairing & Managing Displays](displays.md) for the full steps, what a Display can and cannot do, and how to rename or remove one.

---

## Keyboard Shortcuts

When the Cantus window is focused, and focus is not in a text field, these keys work:

| Key | Action | Description |
| :--- | :--- | :--- |
| <kbd>K</kbd> / <kbd>F11</kbd> | **Toggle Kiosk Mode** | Switches between the normal layout and the 10-foot kiosk lyrics stage. It does not change browser fullscreen. |
| <kbd>Esc</kbd> | **Exit Kiosk Mode** | Leaves the kiosk stage. Outside kiosk mode, closes an auto-hidden track card that is out. |
| <kbd>P</kbd> | **Pin / Auto-hide Track Card** | On Medium and Large layouts only: switches the track card between Pinned and [Auto-hide](#auto-hide-the-track-card). |
| <kbd>[</kbd> | **Lyrics Earlier (-50ms)** | Lowers this device's latency compensation, so lyrics render earlier. Use it when lyrics trail the audio. |
| <kbd>]</kbd> | **Lyrics Later (+50ms)** | Raises this device's latency compensation, so lyrics render later. Use it when lyrics run ahead of the audio. |
| <kbd>T</kbd> | **Cycle Theme** | Switches to the next theme. To pick one directly, use the **Theme** menu in the header. See [Theming](theming.md). |
| <kbd>V</kbd> | **Lyrics / Visualizer** | Swaps the lyrics stage between the lyrics and the [visualizer](theming.md#visualizer), like the **Visualizer** button. Does nothing where the button is hidden. |
| <kbd>M</kbd> | **Cycle Mobile Tab** | On small layouts only: moves between the Lyrics, Track and Sync & Info tabs. |

The <kbd>[</kbd> and <kbd>]</kbd> keys change the device-wide latency compensation (`0` to `1000ms`, default `200ms`), not the per-track **Sync offset**. They also work on a [paired Display](displays.md). See [Timing & Latency Offset Adjustment](timing-and-calibration.md) for how the two adjustments combine. There is no keyboard shortcut to reset either value: use the **Reset** button under **Sync offset** for the track offset.

---

## Connection Status

The dot next to the **Cantus** name shows the connection: green when connected, amber while reconnecting, red otherwise. Hover it for the connection status, round-trip time and poller status. On larger layouts a chip also appears in the middle of the header while something is wrong: the connection is not connected, or Spotify is rate limiting the account (`Rate Limited (...)`). It disappears when things recover.

## Diagnostics HUD

Choose the **Diagnostics HUD** button in the header bar (on small layouts, the overflow menu) to open the diagnostics overlay. It shows live metrics useful for debugging latency and connection quality:

- **Status** and **Transport**: the SignalR connection state (`Connecting`, `Connected`, `Reconnecting`, `Disconnected`) and transport.
- **RTT / NTP Skew**: the round-trip time and estimated clock offset relative to the server.
- **Latency Compensation**: this device's current compensation, as set with <kbd>[</kbd> and <kbd>]</kbd>.
- **Poller Cadence**: the server-side poll state and interval for the active account.
- **Connected Clients** and **Authorized Accounts**.
- **Active User**, **Device** and **Volume**: the Spotify account and device being followed.
- **App Version** and **Commit SHA**: the build you are running.
