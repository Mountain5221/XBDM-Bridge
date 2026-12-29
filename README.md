# XBDM Bridge

Record the traffic between an Xbox 360 tool and a console, then inspect each request and reply offline. The Windows desktop app and CLI forward bytes unchanged and save both directions locally.

**[Download v1.2.0 for Windows x64](https://github.com/Mountain5221/XBDM-Bridge/releases/download/v1.2.0/XbdmBridge-1.2.0-win-x64.zip)** · [Release notes](https://github.com/Mountain5221/XBDM-Bridge/releases/tag/v1.2.0) · [SHA-256 checksum](https://github.com/Mountain5221/XBDM-Bridge/releases/download/v1.2.0/XbdmBridge-1.2.0-win-x64.zip.sha256)

For 64-bit Windows 10 or 11. The ZIP includes .NET. Verify the checksum and extract the entire folder before opening `XbdmBridge.App.exe`. The executables are unsigned, so Windows may show a warning.

![Capture timeline with a local client connected, 18 recorded events, zero gaps and the selected dmversion reply in hex and ASCII](docs/images/capture.png)

*Live capture from an Xbox 360, reached through a local forwarder so its address stays private. Select an event to see the bytes the bridge received.*

## Try it without a console

1. Open `XbdmBridge.App.exe` from the [extracted Windows folder](docs/RELEASE_README.md), or [build from source](#build-from-source).
2. Choose **Help → Open practice recording**. The app opens a synthetic session without starting a listener.
3. Open **Transactions** and select `dbgname`. The reply shows the fictional console name `PRACTICE-XBOX`. Choose **Show request event** to find the original bytes.

## Record a session

**Only connect to a target you have permission to use.** Forwarded commands can change the console. Recordings can contain keys, memory contents and entire files. Read the [privacy guide](docs/PRIVACY.md) before capturing or sharing anything.

1. In **Capture**, enter the console's private IPv4 address and port. Choose **Start capture**.
2. Point your tool at the **Local listener** address shown in the app. The default is `127.0.0.1:730`.
3. Choose **Begin investigation** after entering a name, perform one action in your tool, then choose **Finish investigation**.
4. Choose **Stop & review**. Check for gaps, inspect the replies and use **Saved files** to review any retained transfers.

![Recording from an Xbox 360 with eight transactions grouped by investigation, and the dmversion request and reply shown below the list](docs/images/transactions.png)

*The same recording in **Transactions**. None of the eight requests changes anything on the console.*

See the [capture guide](docs/GETTING_STARTED.md) for storage options and notes. The [CLI capture guide](docs/GETTING_STARTED.md#capture-from-the-command-line) explains how to mark actions from a terminal or an agent.

## How it works

```text
Local tool  <── TCP loopback ──>  XBDM Bridge  <── TCP ──>  Authorized console
                                      │
                                Local journal
                                      │
                            Desktop or CLI review
```

The relay forwards traffic even when the command is unknown. Offline analysis pairs requests with replies where it can identify message boundaries. If decoding stops, you can still inspect the raw events. A recorded send alone cannot confirm what changed on the console.

[Architecture](docs/ARCHITECTURE.md) · [Transport and recording](docs/TRANSPORT.md) · [Command reference evidence](docs/PROTOCOL_EVIDENCE.md)

## Build from source

Install Git, PowerShell 7 and the .NET 10 SDK on Windows. From the repository root, validate the solution and start the desktop app.

```powershell
pwsh -NoProfile -File ./scripts/validate.ps1
dotnet run --project src/XbdmBridge.App -c Release --no-build
```

For CLI help, run `dotnet run --project src/XbdmBridge.Cli -c Release --no-build -- --help`. See [transaction queries](docs/GETTING_STARTED.md#search-proxy-transactions) for filtering recorded requests and reading JSON output, and [Development](docs/DEVELOPMENT.md) for testing and self-contained packaging.

## Project status

XBDM Bridge is in maintenance mode. Work focuses on bug fixes, compatibility and runtime updates. No new features are planned.

Use GitHub Issues for bugs and documentation corrections. See [Contributing](CONTRIBUTING.md) for the review process and [Security](SECURITY.md) for sensitive reports. Keep recordings and unredacted logs out of public reports.

XBDM Bridge is an independent project. Microsoft does not sponsor or endorse it. Xbox and Xbox 360 are trademarks of Microsoft Corporation.

AI tools helped with implementation, testing and documentation.
