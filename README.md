# WheelGesture

Hold the scroll wheel, move the mouse, get a Windows gesture. Works with any mouse that has a clickable wheel, like the gesture button in Logi Options but without needing a Logitech mouse.

| Hold the wheel and move | Default action |
| --- | --- |
| Up | Task View |
| Down | Show desktop |
| Left | Next desktop |
| Right | Previous desktop |
| Just click | Normal middle click |

Keep the wheel held to make several gestures in a row. To repeat the same direction, pause briefly and move again. One long swipe counts as one gesture.

## Options

Right-click the tray icon to:

- choose the action for each direction: Task View, show desktop, switch desktop, Start menu, switch app, snap, maximize, minimize, back, forward, close window, screenshot, or nothing
- **Mirror desktop switching**, which swaps next and previous desktop
- **Pause** (or double-click the icon)
- **Start with Windows**

## Build

Needs 64-bit Windows with .NET Framework 4, which Windows 10 and 11 include. There is nothing else to install:

```
build.cmd
```

This creates `WheelGesture.exe`. It isn't code-signed, so Windows may warn about copies downloaded from the internet.

## Limitations

- Dragging with the wheel held inside an app (panning in Figma or CAD, for example) doesn't work while WheelGesture is active. Pause it first.
- It can't respond while an app running as administrator is in front, unless WheelGesture also runs as administrator.
- If you move the exe, turn **Start with Windows** off and on again.

## Uninstall

Turn off **Start with Windows**, exit from the tray menu and delete the exe. Settings are stored in the registry under `HKEY_CURRENT_USER\Software\WheelGesture`.

## License

[MIT](LICENSE)
