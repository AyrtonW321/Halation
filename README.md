# Halation

Halation lights up the edges of your Windows screen in time with Spotify. The colors come from the album cover, or you can pick your own. It lives in the system tray and is built to use very little CPU.

The name comes from film photography: halation is the glow you see around bright spots on old film.

## Requirements

- Windows 10 version 2004 or later, 64-bit
- The Spotify desktop app

There is nothing to install. Halation compiles with the C# compiler that ships with Windows and has no other dependencies.

## Build and run

```bat
build.bat
Halation.exe
```

`build.bat` compiles the app and runs its self-test. Close Halation first (right-click the tray icon, then Exit), because Windows won't overwrite a running program.

Starting Halation opens the dashboard. Closing the dashboard leaves the light running. Click the tray icon to open it again.

## Settings

| Setting | What it does |
|---|---|
| Glow on | Turns the light on or off |
| Look | Picks the edge style: Glow, Smooth wave, Lines, Blocks or Radio |
| Match the album cover | Takes colors from the current song's cover |
| Use my colors | Uses the colors you pick with the Edit buttons |
| Move colors with the beat | Slides the colors one step around the screen every 4 beats |
| Colors | How many colors to use, 1 to 5 |
| Brightness | 10 to 100% |
| Thickness | How far the light reaches in, as 2 to 20% of screen height |
| Displays | Which monitors light up |

Halation saves these to `settings.txt` next to the program.

## How it works

1. `NowPlaying.cs` watches Spotify through Windows' media controls and reads the title, artist and cover. It sleeps until Windows reports a change.
2. `Palette.cs` finds up to five clearly different hues in the cover. Covers with fewer hues get paler versions of their own colors, and black and white covers get white light.
3. `Beat.cs` captures the sound of the Spotify process only, so calls, games and browser tabs don't affect the light. It tracks a 0 to 1 bass pulse, counts beats so colors can slide every 4 beats, and computes frequency bands and waveform samples for the wave looks, all scaled against recent loudness so quiet Spotify volume still moves the shapes.
4. `Glow.cs` draws four click-through strips along the edges of each screen. Glow keeps its cheap path: draw once, change opacity each frame, and recolor from a lookup table during color slides. Smooth wave, Lines, Blocks and Radio reuse one bitmap per strip and update only the pixels that changed.
5. `Program.cs` runs the tray icon and the frame timer. `Dashboard.cs` is the settings window.

The audio is analyzed in memory and never saved or sent anywhere. Halation makes no network requests.

## CPU use

Measured on an i7-13650HX with simulated music on one 1920 x 1080 display: 2 to 4% of one core at 8% thickness, and up to about 5% at 20%. Radio at 20% thickness costs the most.

When Spotify is paused and the dashboard is closed, CPU use is 0% and no strips exist in any look. Windows does some extra work to draw the strips. Monitors connected through a USB DisplayLink adapter cost the most, so untick those first if you want the lowest use.

## Known limits

- The light also shows over fullscreen games and videos.
- Halation does not start with Windows by itself.
- Windows can renumber monitors after you replug them, which may change which ones are ticked.
