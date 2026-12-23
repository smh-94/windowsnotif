# ToastCorner

A small Windows tray app that moves notification pop-ups to the corner you choose, with a liquid glass settings window.

![The settings window over two different backgrounds](preview.png)

> **Status:** beta. Every push is built and started on Windows by GitHub Actions, but moving, glass and click-through still need testing with real notifications. The image is a rendered preview.

## Features

- Show notifications in any corner, with an adjustable distance from the edges
- Make notifications translucent (30–100%), with an optional frosted panel behind them
- Click through notifications to what's underneath, except on the X
- Preview changes with a test notification as you make them
- Start with Windows
- Update from GitHub releases

## Build and run

You need 64-bit Windows 10 or 11. There is nothing to install, because the build uses the C# compiler included with Windows.

1. Download the repo and extract it to a folder you'll keep.
2. Double-click `build.bat`. It creates `ToastCorner.exe` and starts it.
3. Pick a corner and click **Send test notification**.

Closing the settings window keeps the app in the tray. Double-click the tray icon to open it again. To quit, right-click the icon and choose **Exit**. Do this before rebuilding too.

## Settings

| Setting | What it does | Default |
| --- | --- | --- |
| Position | Corner where notifications appear | Top right |
| Side distance | Gap from the left or right edge, 0-300 px | 0 px |
| Top/bottom distance | Gap from the top or bottom edge, 0-300 px | 0 px |
| Notification opacity | How solid notifications are, 30-100% | 80% |
| Window frost | How cloudy the settings window's glass is, 20-90% | 55% |
| Glass behind notifications | Blurred panel behind see-through notifications (not shown at 100% opacity) | On |
| Click through, except the X | Clicks pass to whatever is under the notification | On |
| Preview changes as you make them | Shows a test notification when you adjust how notifications look or behave | On |
| Start with Windows | Opens in the tray when you sign in | Off |
| Check for updates daily | Looks for a new release | On |

Settings are saved for the current user in the registry, under `HKCU\Software\ToastCorner`.

## Updates

The app checks this repo's latest release shortly after it starts and once a day. You can turn that off in settings. To install an update, right-click the tray icon and choose **Update to ...**. The download is checked against GitHub's SHA-256 before it replaces the old version. Update checks only work while the repo is public.

To publish a new version:

1. Raise `AssemblyVersion` at the top of `ToastCorner.cs` and push it.
2. On GitHub, go to **Releases > Draft a new release**, create a matching tag such as `v1.1.0`, and publish. Pushing the tag with git works too.

GitHub Actions then builds the app on Windows, checks that it starts, and attaches `ToastCorner.exe` to the release after a minute or two. Don't mark a release as a pre-release, because the updater only sees full releases.

## How it works

- **Moving:** a `SetWinEventHook` listener spots the notification window, and `SetWindowPos` moves it.
- **Click-through:** the notification gets the `WS_EX_TRANSPARENT` style, which is removed while the mouse is over the X. UI Automation finds the X.
- **Settings window glass:** the app captures the screen behind the window, blurs it, bends it around the rim and tints it, about 20 times a second.

## Project files

| File | Contents |
| --- | --- |
| `ToastCorner.cs` | Tray app, notification handling and settings window |
| `Updater.cs` | Update check, download and install |
| `build.bat` | Local build |
| `.github/workflows/build.yml` | Windows build, startup check and releases |

## Limitations

- Notifications are found by their English window title. For other languages, change `ToastTitle` in `ToastCorner.cs`.
- Click-through also blocks Reply and other notification buttons.
- Apps that draw their own pop-ups are not affected.
- The settings window doesn't appear in screenshots, because it is excluded from screen capture.
