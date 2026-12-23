<img src="logo.png" width="96" alt="ToastCorner logo">

# ToastCorner

A small Windows tray app that moves notification pop-ups to the corner you choose, and redraws them on liquid glass.

![A glass notification during its orange arrival glow, and expanded to show the whole message](notification.png)

![The settings window over two different backgrounds](preview.png)

> **Status:** beta. Checked with real notifications on Windows 11 and on Windows Server 2022, which uses the Windows 10 notification design. The notification images are real captures of a test build on Windows 11. The settings window image is a rendered preview.

## Features

- Show notifications in any corner, with an adjustable distance from the edges
- Redraw notifications on liquid glass that bends and blurs what's behind it, live
- Set how clear or cloudy the glass is, or turn it off and just make notifications translucent
- Expand a long notification with the arrow in its bottom right corner to read the whole message
- Flash a soft orange glow around the edges when a notification arrives, as strong or faint as you like
- Click through notifications to what's underneath, while the X and the arrow still work
- Preview changes with a test notification as you make them
- Start with Windows
- Update from GitHub releases, with a button in settings

## Install

You need 64-bit Windows 10 or 11.

1. Download `ToastCorner.exe` from the [latest release](https://github.com/smh-94/windowsnotif/releases/latest).
2. Put it in a folder you'll keep, such as `Documents\ToastCorner`, and run it. Windows may show a SmartScreen warning because the app isn't signed. To continue, choose **More info > Run anyway**.
3. Pick a corner and click **Send test**. If nothing appears, check that Do Not Disturb is off in Windows.

Closing the settings window keeps the app in the tray. Double-click the tray icon to open it again. To quit, right-click the icon and choose **Exit**.

To uninstall, turn off **Start with Windows**, exit the app and delete its folder. You can also delete its saved settings, in the registry under `HKCU\Software\ToastCorner`.

## Settings

| Setting | What it does | Default |
| --- | --- | --- |
| Position | Corner where notifications appear | Top right |
| Side distance | Gap from the left or right edge, 0-300 px | 0 px |
| Top/bottom distance | Gap from the top or bottom edge, 0-300 px | 0 px |
| Notification opacity | How solid notifications are, 30-100% | 100% |
| Notification frost | How cloudy the notification glass is, 10-90%. Needs liquid glass | 45% |
| Window frost | How cloudy the settings window's glass is, 20-90% | 55% |
| Orange glow | Strength of the two flashes when a notification arrives, 0-100%. 0% turns it off. Needs liquid glass | 100% |
| Liquid glass notifications | Redraws notifications on refracting glass | On |
| Click through, except the X | Clicks pass to whatever is under the notification. The arrow still works | On |
| Preview changes as you make them | Shows a test notification when you adjust how notifications look or behave | On |
| Start with Windows | Opens in the tray when you sign in | Off |
| Check for updates daily | Looks for a new release | On |

If you move `ToastCorner.exe`, turn **Start with Windows** off and on again so it points to the new place.

## Expanding a notification

When a message is cut short, an arrow appears in the bottom right corner of the glass. Click it to open the whole message, which stays on screen until you close it with the X. Click the arrow again to shrink it, and it closes by itself after a few seconds. New notifications stack next to it.

Opening a message dismisses the original notification, so buttons such as Reply aren't available in the expanded view.

## Updates

The app checks this repo's latest release shortly after it starts and once a day. You can turn that off in settings. To check yourself, click **Check for updates** in settings or in the tray menu. When a new version is ready, the button turns blue and says **Update to ...**. The download is checked against GitHub's SHA-256 before it replaces the old version. It asks before installing, then restarts the app.

## Build from source

There is nothing to install, because the build uses the C# compiler included with Windows. If the app is running, exit it first. Then download the repo and double-click `build.bat`, which creates `ToastCorner.exe` and starts it.

## Publish a new version

1. Raise `AssemblyVersion` at the top of `ToastCorner.cs` and push it.
2. On GitHub, go to **Releases > Draft a new release**, create a matching tag such as `v1.1.0`, and publish. Pushing the tag with git works too.

GitHub Actions then builds the app on Windows, checks that it starts, and attaches `ToastCorner.exe` to the release after a minute or two. Don't mark a release as a pre-release, because the updater only sees full releases. The repo must stay public for update checks to work.

## How it works

- **Moving:** a `SetWinEventHook` listener spots the notification window, and `SetWindowPos` moves it.
- **Click-through:** the notification gets the `WS_EX_TRANSPARENT` style, which is removed while the mouse is over the X. UI Automation finds the X.
- **Glass:** the app captures the screen behind the window, blurs it, bends it around the rim and tints it, many times a second. Nothing captured is saved or sent anywhere.
- **Notification glass:** `PrintWindow` copies the notification's contents, and the app redraws the text and icons on glass. The real notification stays on top, nearly invisible, so the X still works. If the contents can't be copied, the real notification is shown instead.
- **Expanding:** UI Automation gives the full text of the message, even when the notification cuts it short.

## Project files

| File | Contents |
| --- | --- |
| `ToastCorner.cs` | Tray app, notification handling and settings window |
| `Updater.cs` | Update check, download and install |
| `ToastCorner.ico`, `logo.png` | App icon and logo |
| `build.bat` | Build script, also used by GitHub Actions |
| `.github/workflows/build.yml` | Windows build, startup check and releases |

## Limitations

- Notifications are found by their English window title. For other languages, change `ToastTitle` in `ToastCorner.cs`.
- Click-through also blocks Reply and other notification buttons, and opening a notification by clicking it. Turn it off when you need them.
- Apps that draw their own pop-ups are not affected.
- The settings window and glass notifications don't appear in screenshots or screen shares, because they are excluded from screen capture.
- Notification glass, the arrow and the glow need Windows 10 version 2004 or later.
- If the app is force-closed while a notification is showing, notifications can stay invisible until it is started again.

## License

[MIT](LICENSE)
