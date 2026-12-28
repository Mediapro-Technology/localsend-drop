# Contributing to LocalSend Drop

- **Bugs and ideas:** [open an issue](https://github.com/Mediapro-Technology/localsend-drop/issues). For a bug, add your Windows version, the app version and the steps. `%APPDATA%\LocalSendDrop\crash.log` helps if the app froze or crashed. Never attach files from the `hangs` folder: they hold the app's memory, including its keys.
- **Code:** open an issue first for anything bigger than a small fix. Keep a pull request to one change, and run the tests: `dotnet test tests/LocalSendDrop.Tests`.
- **Licence:** the project uses the [Apache License 2.0](LICENSE). Code you contribute is under the same licence.

## Build

Needs the .NET 9 SDK and the Windows SDK; rebuilding the right-click handler also needs Visual Studio's C++ tools.

```powershell
./release.ps1 <version> "What changed"   # build exe + signed msix, tag, publish the GitHub release
```

Signing uses a self-made `CN=Mediapro Technology` certificate whose private key is kept outside the repo. Back it up: a new key means every PC has to trust a new certificate.

Before a release, `tests/window-check.ps1` opens every window at 100 to 300% scaling, checks that each one is whole and readable, and saves a picture of each. `-Real` does it on the real monitors at different scalings and at text size 225%, `-Live` with windows that stay open while the scaling changes; both put your Windows settings back. Look at the pictures.

Diagnostics: `LocalSendDrop.exe --list` prints the devices it can see; `--send <path> <name>` sends without the UI.

## How it works

| File | Role |
|---|---|
| `Discovery.cs` | Multicast announce on 224.0.0.167:53317; peers answer via `POST /register` |
| `Server.cs` | HTTPS receiver (Kestrel) on 53317, or the next free port |
| `Protocol.cs` | Sending: `prepare-upload`, then `upload` per file |
| `Identity.cs` | Self-signed RSA certificate (its SHA-256 is the device fingerprint) and settings |
| `DropPanel.cs`, `IncomingCard.cs`, `SettingsForm.cs`, `Theme.cs` | The UI |
| `WindowFit.cs` | The size, scale and place of every window: whole, inside its screen, at any scaling. A new window derives from `ScaledForm` |
| `WindowCheck.cs` | `--window-check <folder>`: opens every window, looks for faults and saves a picture of each |
| `Packaging.cs` | Package detection, certificate trust, installing the MSIX (and moving a plain .exe into it) |
| `Updater.cs` | Self-update from GitHub releases, verified against the asset's SHA-256 digest |
| `Shell.cs` | Pipe that batches multi-file right-click selections; classic menu entry for a plain .exe |
| `shell/` | Package manifest, C++ `IExplorerCommand` right-click handler, `build.ps1` that packages, signs and builds the setup |
| `setup/` | `LocalSendDrop-Setup.exe` (C++): carries the certificate and package, trusts one and installs the other |

Settings, identity and history live in `%APPDATA%\LocalSendDrop`.
