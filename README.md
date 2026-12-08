# SunSnap

*Formerly SnapDock. Upgrading from it moves your captures, settings and start-with-Windows setting over automatically.*

A small screenshot tool for Windows: press a shortcut, drag (or click a window or UI element it snaps to), mark it up, and it lands in an editor that keeps all your captures.

It was written to survive docking and undocking a laptop: it reads the monitor layout fresh on every capture and keeps its windows on screens that exist.

## Features

- Capture with a global shortcut (Print Screen by default; change it from the tray icon).
- Snaps to windows, panels and controls as you hover; the mouse wheel steps to the larger or smaller element.
- Magnifier and pixel guides while selecting.
- Mark up straight away on the capture, or later in the editor: arrows, boxes, ellipses, highlighter, pen, text, callouts (filled or outline), numbered steps, blur and crop.
- Shapes can be moved after drawing and can extend past the edge of the image.
- Every capture is saved as a PNG in `Pictures\SunSnap` and copied to the clipboard. Markup stays editable.
- Follows the Windows light or dark setting.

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

## Running it

Needs 64-bit Windows 10 or 11. The Releases page has two downloads of the same app:

| File | Size | Use it if |
|---|---|---|
| `SunSnap.exe` | about 70 MB | You just want it to work. .NET is built in, nothing else to install. |
| `SunSnap-small.exe` | under 1 MB | You already have the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed. |

Download one and run it; there's no installer. It sits in the system tray. Right-click the tray icon for options, including "Start with Windows".

Windows may warn that the app is from an unknown publisher, because it isn't code-signed. Choose "More info" → "Run anyway" if you trust where you got it.

## Building it

Needs the .NET 10 SDK.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This closes SunSnap if it's running, then makes both downloads in `dist\`: `SunSnap.exe` (self-contained) and `SunSnap-small.exe` (needs .NET 10).

`SunSnap.exe --selftest <folder>` renders the editor and capture toolbar to PNGs and runs a few checks, for development.

## Where things are stored

- Captures: `Pictures\SunSnap\*.png`, with editable markup in the hidden `.sunsnap` folder next to them.
- Settings and error log: `%APPDATA%\SunSnap`.
