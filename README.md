# ToastCorner

A small Windows tray app that moves notification pop-ups to the corner you choose, with a liquid glass settings window.

![The settings window over two different backgrounds](preview.png)

> **Status:** compiles, but not yet tested on Windows. The image is a rendered preview.

## Features

- Show notifications in any corner, with an adjustable distance from the edges
- Make notifications translucent (30–100%), with an optional frosted panel behind them
- Click through notifications to what's underneath, except on the X
- Start with Windows
- Update from GitHub releases

## Build and run

Download the repo and double-click `build.bat`. It uses the C# compiler included with 64-bit Windows, so there is nothing to install. It creates `ToastCorner.exe` and starts it.

Closing the settings window keeps the app in the tray. To quit, right-click the tray icon and choose **Exit**. Do this before rebuilding too.

## Updates

The app checks this repo's latest release shortly after it starts and once a day. You can turn that off in settings. To install an update, right-click the tray icon and choose **Update to ...**. The download is checked against GitHub's SHA-256 before it replaces the old version. Update checks only work while the repo is public.

To publish a new version:

1. Raise `AssemblyVersion` at the top of `ToastCorner.cs` and push it.
2. Push a matching tag, for example `git tag v1.1.0 && git push origin v1.1.0`.

GitHub Actions then builds the app on Windows, checks that it starts, and publishes the release.

## How it works

- **Moving:** a `SetWinEventHook` listener spots the notification window, and `SetWindowPos` moves it.
- **Click-through:** the notification gets the `WS_EX_TRANSPARENT` style, which is removed while the mouse is over the X. UI Automation finds the X.
- **Settings window glass:** the app captures the screen behind the window, blurs it, bends it around the rim and tints it, about 20 times a second.

## Limitations

- Notifications are found by their English window title. For other languages, change `ToastTitle` in `ToastCorner.cs`.
- Click-through also blocks Reply and other notification buttons.
- Apps that draw their own pop-ups are not affected.
- The settings window doesn't appear in screenshots, because it is excluded from screen capture.
