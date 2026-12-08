# SunSnap

A small screenshot tool for Windows. Press a shortcut, drag a box (or click the window, panel or button it snaps to), mark it up, and it lands in an editor that keeps all your captures.

It was written to survive docking and undocking a laptop: it reads the monitor layout fresh on every capture and keeps its windows on screens that exist, so it doesn't glitch or need restarting after you move between desks.

**[Download the latest version](https://github.com/wiztek88/SunSnap/releases/latest)** · Free and open source · No account, no ads, no tracking

![The SunSnap editor with arrows, callouts, a highlight and numbered steps on a capture](docs/editor.png)

## Features

- **Capture with one shortcut.** Print Screen by default; change it from the tray icon.
- **Snaps to what's under the mouse.** Windows, panels and controls highlight as you hover; click to capture exactly that. Scroll to step out to the bigger element or in to a smaller one.
- **Magnifier and pixel guides** while you drag a selection.
- **Mark up straight away** on the capture, or later in the editor: arrows, boxes, ellipses, highlighter, pen, text, callouts (filled or outline), numbered steps, blur and crop.
- **Edit afterwards.** Shapes can be moved, resized and deleted at any time, and can extend past the edge of the image.
- **Everything is kept.** Each capture is saved as a PNG in `Pictures\SunSnap` and copied to the clipboard, and its markup stays editable.
- **Light and dark**, following your Windows setting.

![Marking up a capture straight away with the capture toolbar](docs/capture.png)

![Hovering highlights the element SunSnap will capture](docs/snapping.png)

## Download and run

Needs 64-bit Windows 10 or 11. The [Releases page](https://github.com/wiztek88/SunSnap/releases/latest) has two downloads of the same app:

| File | Size | Use it if |
|---|---|---|
| `SunSnap.exe` | about 70 MB | You just want it to work. .NET is built in, nothing else to install. |
| `SunSnap-small.exe` | under 1 MB | You already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed. |

Download one and run it; there's no installer. It sits in the system tray. Right-click the tray icon for options, including "Start with Windows".

Windows may warn that the app is from an unknown publisher, because it isn't code-signed. Choose "More info" → "Run anyway" if you trust where you got it.

*Upgrading from SnapDock (SunSnap's old name)? Your captures, settings and start-with-Windows setting move over automatically the first time SunSnap starts.*

## Shortcuts

| Where | Keys | Does |
|---|---|---|
| Anywhere | Print Screen (or your choice) | New capture |
| Editor | V A R E H P T N B C L O | Select, Arrow, Rectangle, Ellipse, Highlight, Pen, Text, Step, Blur, Crop, Callout, Outline callout |
| Editor | Ctrl+C / Ctrl+S / Ctrl+Shift+S | Copy image / Save / Save as |
| Editor | Ctrl+Z / Ctrl+Y | Undo / Redo |
| Editor | Ctrl+N | New capture |
| Editor | Ctrl+E | Open the library folder |
| Editor | Ctrl+0 / Ctrl+1 | Fit / 100% |
| Editor | Delete | Delete the selected shape |
| Editor | Mouse wheel over a step | Make the step number bigger or smaller |

## Privacy

SunSnap works entirely on your PC. It doesn't connect to the internet, has no account, and collects no data. Captures stay in your Pictures folder unless you copy or share them yourself.

## Where things are stored

- Captures: `Pictures\SunSnap\*.png`, with editable markup in the hidden `.sunsnap` folder next to them.
- Settings and error log: `%APPDATA%\SunSnap`.

To remove SunSnap, exit it from the tray icon, untick "Start with Windows" first if you'd set it, and delete the `.exe` and the `%APPDATA%\SunSnap` folder. Your captures stay in `Pictures\SunSnap`.

## Support

SunSnap is free. If it saves you time, you can [buy me a coffee on Ko-fi](https://ko-fi.com/wiztek) ☕. There's also a link in the tray menu.

Found a bug or have an idea? [Open an issue](https://github.com/wiztek88/SunSnap/issues).

## Building it

Needs the .NET 10 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This closes SunSnap if it's running, then makes both downloads in `dist\`: `SunSnap.exe` (self-contained) and `SunSnap-small.exe` (needs .NET 10).

`SunSnap.exe --selftest <folder>` renders the editor and capture toolbar to PNGs and runs a few checks, for development.

## Licence

[MIT](LICENSE): free to use, change and share, with no warranty.
