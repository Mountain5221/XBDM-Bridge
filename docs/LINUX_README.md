# XBDM Bridge CLI for Linux x64

Extract the entire archive on a glibc-based x64 Linux system. The CLI includes .NET 10. Keep the executable and its libraries together.

```sh
tar -xzf XbdmBridge-*-linux-x64.tar.gz
cd XbdmBridge-*-linux-x64
./XbdmBridge.Cli --version
./XbdmBridge.Cli --help
./XbdmBridge.Cli recordings
```

The default research root is `$XDG_DATA_HOME/XbdmBridge` or `~/.local/share/XbdmBridge` when that variable is unset. Use `--root FOLDER` to choose a different location for one command. The storage setting in `storage.local.json` beside the CLI applies when you omit `--root`.

## Try it offline

Run `./XbdmBridge.Cli practice` and copy the printed path. Pass that path to `activity` to read the first investigation.

```sh
printf 'Paste the practice recording path: '
IFS= read -r recording
./XbdmBridge.Cli activity "$recording" --investigation 1
```

## Capture

Read the [privacy guide](PRIVACY.md) first. A local client can send commands that change the console. Choose an authorized private IPv4 target for each start. This example uses a loopback mock on port 7310.

```sh
./XbdmBridge.Cli capture --target 127.0.0.1 --target-port 7310 --port 0 --json
```

Keep stdin open and wait for `ready`. Point your client at the reported listener. Send `begin NAME`, `finish` and `stop` on separate lines. Ctrl+C, EOF and SIGTERM also request shutdown. Wait for `stopped` and check `complete` before reading the journal.

See the [CLI guide](GETTING_STARTED.md#command-line), [transport guide](TRANSPORT.md) and [protocol evidence](PROTOCOL_EVIDENCE.md). For shell examples, use `./XbdmBridge.Cli` in place of the Windows executable.

The project license is in `LICENSE.txt`. The bundled runtime license and third-party notices are under `licenses/Microsoft.NETCore.App`.
