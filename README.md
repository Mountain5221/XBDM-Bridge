# XBDM Bridge

Record authorized Xbox 360 debug traffic on Windows and inspect it offline. The desktop app forwards traffic unchanged between a local tool and a selected console. The command line works with saved recordings.

**Maintenance mode.** Current work focuses on bug fixes, compatibility and runtime servicing. No new features are planned.

AI tools helped with implementation, testing and documentation.

## Get started

From a Windows x64 release folder, open `XbdmBridge.App.exe`. Open **Help** and choose a practice recording to explore the interface without connecting to hardware. For live use, read the [capture guide](docs/GETTING_STARTED.md) and [recording privacy guide](docs/PRIVACY.md) first.

Only use targets you are authorized to access. Forwarded commands can change the console. Recordings may contain secrets and complete files. Keep them out of public issues.

## Build from source

On Windows with Git, PowerShell 7 and the .NET 10 SDK, run these commands from the repository root.

```powershell
pwsh -NoProfile -File ./scripts/validate.ps1
dotnet run --project src/XbdmBridge.App -c Release --no-build
```

For the offline CLI, run `dotnet run --project src/XbdmBridge.Cli -c Release --no-build -- --help`.

## Guides

- [Using the downloaded build](docs/RELEASE_README.md) and [recording a session](docs/GETTING_STARTED.md)
- [Transport and recording behavior](docs/TRANSPORT.md) and [command reference evidence](docs/PROTOCOL_EVIDENCE.md)
- [Architecture](docs/ARCHITECTURE.md) and [development and packaging](docs/DEVELOPMENT.md)

Use GitHub Issues for bugs and documentation corrections. Read [Contributing](CONTRIBUTING.md) before proposing changes and [Security](SECURITY.md) for sensitive reports.

Licensed under the [MIT License](LICENSE).
