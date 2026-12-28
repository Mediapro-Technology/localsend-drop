# LocalSend Drop: AirDrop-style file sharing for Windows teams

**Drag a file to the corner of your screen, drop it on a colleague's PC or phone, done.** LocalSend Drop is a Windows app for sending files between PCs and phones on the same local network (LAN or Wi-Fi). No cloud, no account, no USB stick. It works with the [LocalSend](https://localsend.org) apps for Windows, macOS, Linux, Android and iOS.

[![Latest release](https://img.shields.io/github/v/release/Mediapro-Technology/localsend-drop?label=latest%20release&color=ff8100)](https://github.com/Mediapro-Technology/localsend-drop/releases/latest)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20and%2011-0f1011)
[![Licence: Apache 2.0](https://img.shields.io/badge/licence-Apache%202.0-0f1011)](LICENSE)

### [⬇ Download for Windows](https://github.com/Mediapro-Technology/localsend-drop/releases/latest/download/LocalSendDrop-Setup.exe)

![Dragging a PDF to the top left corner opens a list of nearby devices. It is dropped on STUDIO-PC, accepted there, and saved to Downloads.](docs/images/drag-to-corner.gif)

<sub>The app's own windows, shown with sample names on a drawn desktop.</sub>

## Why teams use it

- **It is always there.** No window to open first: the drop zone waits in a corner of the screen.
- **Files stay in the office.** They go straight from one device to the other over your own network.
- **Nothing to set up per person.** No accounts, shared folders or passwords. PCs find each other.
- **Phones and Macs join in.** They use the normal LocalSend app, or just scan a QR code.

## Features

**Send and receive with any LocalSend device**

- Drag files or folders to the corner, or right-click in Explorer and choose **Send with LocalSend Drop**
- Send to one device, to everyone nearby, or to a group such as "Design team"
- Collect files from several folders on the **Shelf**, then send them together
- Send copied text with `Ctrl+Alt+S`, or a screenshot with `Ctrl+Alt+Shift+S`
- Accept or decline each transfer, or accept known devices automatically
- Share with a phone that has no app: it scans a QR code and uses its browser

**Extra, when both PCs run LocalSend Drop**

- Share one mouse and keyboard between paired PCs, and drag files across
- Continue a large transfer after a short connection drop
- Ask a PC for a file, or show it your screen (view only)

![The list of nearby devices, and a conversation with another PC](docs/images/panel-and-messages.png)

## Install

You need 64-bit Windows 10 (version 2004 or later) or Windows 11, and permission to approve an administrator prompt.

1. Download **[LocalSendDrop-Setup.exe](https://github.com/Mediapro-Technology/localsend-drop/releases/latest/download/LocalSendDrop-Setup.exe)** and open it.
2. If Windows SmartScreen appears, choose **More info**, then **Run anyway**. See [why it appears](#why-does-windows-show-a-warning).
3. Choose **Yes** when Windows asks for permission. The app installs and starts.
4. Drag a file to the top left corner of your screen.

Do this on each PC, signed in as the person who will use it. If the LocalSend app is running on the same PC, quit it: LocalSend Drop takes its place there.

<details>
<summary>Install from PowerShell instead</summary>

Run PowerShell as administrator, then:

```powershell
irm https://github.com/Mediapro-Technology/localsend-drop/releases/latest/download/install.ps1 | iex
```

</details>

The app starts with Windows and updates itself from this repo's [releases](https://github.com/Mediapro-Technology/localsend-drop/releases). You can turn both off in Settings. To uninstall, use Windows **Settings > Apps**.

## Works with

| Device | What to install |
|---|---|
| Windows 10 and 11 | LocalSend Drop, or [LocalSend](https://localsend.org/download) |
| macOS, Linux | [LocalSend](https://localsend.org/download) |
| Android, iPhone, iPad | [LocalSend](https://localsend.org/download), or nothing: scan the QR code |

## Questions

### Do my files go through the internet?

No. Files and messages go directly between devices on your local network. There is no server of ours and no account. The app itself does use the internet for one thing: checking GitHub for updates, which you can turn off.

### Is the transfer encrypted?

Transfers between LocalSend Drop PCs use HTTPS, and so do transfers with LocalSend devices that have encryption on, which is LocalSend's default. **The QR code option is different:** it uses plain HTTP so that phones show no certificate warning. Its link is random, and stops working when you close the window or after an hour. Use it only on a network you trust.

### Can anyone on the network send me files?

They can ask. By default you accept or decline every transfer. **Do not disturb** declines them all.

### The other device does not show up. What can I check?

- Both devices are on the same network, and not on a guest Wi-Fi that keeps devices apart.
- LocalSend Drop or LocalSend is running on the other device.
- Windows has the network set to **Private**. A Public network can block incoming connections. Only change this on a network you trust.
- Your firewall allows port 53317 (TCP and UDP). The setup adds the Windows Firewall rules for you.

### Why does Windows show a warning?

The setup is signed with our own certificate, not one bought from a certificate authority, so Windows does not know the publisher. The setup adds that certificate to the PC's trusted ones, because Windows only installs the app package once it trusts it.

### Is this the official LocalSend app?

No. LocalSend Drop is a separate Windows app made by MediaPro Technologies. It is not affiliated with the LocalSend project.

## Contributing

Found a bug or missing something? [Open an issue](https://github.com/Mediapro-Technology/localsend-drop/issues) with your Windows version, the app version (at the bottom of Settings) and what happened. To build the app or change the code, see [CONTRIBUTING.md](CONTRIBUTING.md).

## Credits

LocalSend Drop speaks the [LocalSend protocol](https://github.com/localsend/protocol), created by the [LocalSend](https://github.com/localsend/localsend) project. Thank you to its authors: the phone, Mac and Linux side of this works because of them. QR codes are made with [QRCoder](https://github.com/Shane32/QRCoder).

## Licence

LocalSend Drop is open source under the [Apache License 2.0](LICENSE), the same licence as LocalSend. Copyright 2026 MediaPro Technologies. The licences of the parts it includes (.NET, QRCoder) are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
