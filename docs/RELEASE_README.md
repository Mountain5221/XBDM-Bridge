# XBDM Bridge

XBDM Bridge sits between an Xbox 360 tool on your PC and your console. It passes the tool's traffic through unchanged, records both directions, and lets you read the recordings offline.

This file is for the downloaded Windows folder. Building from source is covered in the project repository.

## What's in this folder

- `XbdmBridge.App.exe`: the desktop app. Start here.
- `XbdmBridge.Cli.exe` provides foreground capture and offline analysis.
- [GETTING_STARTED.md](GETTING_STARTED.md): the full user guide.
- [TRANSPORT.md](TRANSPORT.md): how forwarding and recording behave.
- [PRIVACY.md](PRIVACY.md) explains local data, exports and cleanup.
- [PROTOCOL_EVIDENCE.md](PROTOCOL_EVIDENCE.md) explains reply codes, command sources and build differences.
- `LICENSE.txt` contains the XBDM Bridge MIT license.
- `licenses/` contains the bundled .NET runtime licenses and notices.

Everything else in the folder is needed by the two programs. Keep the folder together.

## Requirements

64-bit Windows 10 or 11. Nothing else needs to be installed: .NET is included in the folder.

## First start

1. Extract the whole ZIP to a folder of your choice, for example `C:\Tools\XbdmBridge`. Don't run it from inside the ZIP.
2. Open `XbdmBridge.App.exe`. The programs are not signed, so Windows may show a "Windows protected your PC" message; choose **More info**, then **Run anyway**.
3. To learn the app without a console, open **Help → Open practice recording**.

The version is shown in **Help** and **Settings**, and by `XbdmBridge.Cli.exe --version`.

## Record a session

1. In **Capture**, enter your console's IPv4 address and port, then choose **Start capture**. The app connects only to the address shown.
2. When the app shows **Waiting for Xbox tool**, point your Xbox tool at the **Local listener** address (`127.0.0.1`, port 730 by default) instead of the console.
3. Use your tool as normal. To mark one action, enter a name, choose **Begin investigation**, do the action, and choose **Finish investigation**.
4. Choose **Stop & review**. The recording opens in **Recordings**.

A connected tool can change the real console. The app only forwards and records; it does not stop a tool from doing anything. See `GETTING_STARTED.md` for the details of each screen.

## Where your data is stored

By default, recordings, notes and saved file copies go in `%LOCALAPPDATA%\XbdmBridge` (paste that into the File Explorer address bar to open it). **Settings → Open data folder** opens the location in use. In **Settings** you can instead keep data beside the program (**Portable**) or in a folder you choose (**Custom**); the change applies at the next start and existing files are not moved.

Recordings can contain private data from your console. Keep them private.

## Command line

Use the command line for [foreground capture](GETTING_STARTED.md#capture-from-the-command-line) and offline review. It uses the same storage as the desktop app in this folder, so it sees the same recordings. To use another folder, pass `--root FOLDER` or use `--root .` for the current folder.

```powershell
cd C:\Tools\XbdmBridge
.\XbdmBridge.Cli.exe recordings
.\XbdmBridge.Cli.exe overview <recording file>
.\XbdmBridge.Cli.exe --help
```

## Help

- **Help** in the app has guide topics and the practice recording.
- **Reference** in the app covers the reviewed XBDM commands, JRPC2 operations and XDRPC's `rpc` command.
- [GETTING_STARTED.md](GETTING_STARTED.md) in this folder is the full guide, including every command-line example.

## License

XBDM Bridge is released under the MIT License. See `LICENSE.txt` for the project license and the folders under `licenses` for the separate .NET and Windows Desktop runtime terms and third-party notices.
