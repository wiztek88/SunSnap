# SnapDock

A small screenshot tool for Windows: press a shortcut, drag (or click a window or UI element it snaps to), mark it up, and it lands in an editor that keeps all your captures.

It was written to survive docking and undocking a laptop: it reads the monitor layout fresh on every capture and keeps its windows on screens that exist.

## Features

- Capture with a global shortcut (Print Screen by default; change it from the tray icon).
- Snaps to windows, panels and controls as you hover; the mouse wheel steps to the larger or smaller element.
- Magnifier and pixel guides while selecting.
- Mark up straight away on the capture, or later in the editor: arrows, boxes, ellipses, highlighter, pen, text, callouts (filled or outline), numbered steps, blur and crop.
- Shapes can be moved after drawing and can extend past the edge of the image.
- Every capture is saved as a PNG in `Pictures\SnapDock` and copied to the clipboard. Markup stays editable.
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

Needs Windows 10 or 11 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

Download `SnapDock.exe` from the Releases page and run it. It sits in the system tray. Right-click the tray icon for options, including "Start with Windows".

## Building it

Needs the .NET 10 SDK.

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

This makes `dist\SnapDock.exe`. Close SnapDock first if it's running, or the file is locked.

`SnapDock.exe --selftest <folder>` renders the editor and capture toolbar to PNGs and runs a few checks, for development.

## Where things are stored

- Captures: `Pictures\SnapDock\*.png`, with editable markup in the hidden `.snapdock` folder next to them.
- Settings and error log: `%APPDATA%\SnapDock`.
