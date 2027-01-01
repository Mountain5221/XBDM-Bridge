# Getting started with XBDM Bridge

For Linux x64, start with the [command line](#command-line) and [capture instructions](#capture-from-the-command-line).

## Practice with a saved recording

Open **Help → Open practice recording**. This saves and opens a small made-up recording without starting a capture. In **Activity & investigations**, select **Read console information** and choose **View source events**. Compare the four requests in that investigation with the startup and goodbye around it. Look at `getmem` and its `01020304` reply, then at `practice_unknown`, which got an error reply. The bytes are made up for learning.

## Record a session

In **Capture**, enter your console's IPv4 address and port, or a loopback mock for testing. **Start capture** connects only to the address shown. Setup problems appear beside the console or listener fields. When the app shows **Waiting for Xbox tool**, connect your tool to the **Local listener** address on `127.0.0.1`. The local port defaults to 730; use 0 to pick a free port, then copy the address after starting. **Local client connected** means your tool is connected to the app. A connected tool can change the real console.

Wait a few seconds after your tool connects. Enter an investigation name, choose **Begin investigation**, do one action in your tool, and choose **Finish investigation**. **Stop & review** stops the capture and opens the recording in **Recordings → Activity & investigations**, at the latest investigation, or at **Whole recording** when there are none. Before review, the app saves copies of any file transfers; choose **Stop saving files** to end that early, or clear **Save copies of transferred files when capture stops** to skip it every time. Background traffic can overlap your action, so check the console itself to confirm a change.

### Skip file copies

Clear **Save copies of transferred files when capture stops** if you don't want copies in **Saved files**. You can change it before or during a capture. If the app warns that it couldn't save your choice, it applies until you close the app. Verify the setting after restarting. The recording still contains every transferred byte, so it doesn't get smaller, and large transfers still count toward the capture limits.

To save a copy later, open the recording and use **Save local copy** or **Scan for unsaved transfers**. The automatic scan checks beyond the first page of requests. It allows 15 seconds and up to 16 new save attempts per pass on journals up to 64 MiB. Repeat the scan to continue past saved copies. For larger journals, use **Save local copy** on individual requests.

### Development kits

Development kits use the same port as other Xbox 360 consoles, 730, so no special mode is needed. **This has not been tested on a real development kit.** Before you start:

- Enter the kit's **debug** IP address. A kit has two addresses, and the game (title) address is not the one debug tools use. The debug address is in the kit's launcher under **Network Settings → Debug Configuration**.
- The debug address must be a private IPv4 address (10.x, 172.16–31.x or 192.168.x).
- Point your tool at `127.0.0.1` by address. The bridge relays TCP connections only, so finding consoles by name or by scanning the network does not go through it. Tools that can't use an address, or that connect to the kit directly, are not recorded.
- If the kit is locked or needs a password, your tool still has to sign in. The bridge passes that exchange through and records it, but may not be able to decode what follows. Treat the recording as sensitive.

## Find and open recordings

Search **Recordings** by name, source or UTC date, and filter by source; the filter lists only sources present, with counts, and its tooltips explain each. Click a column header to sort. The list shows the start time from standard recording filenames, or the file's modified time for other files (the time tooltip says which). Select a row to see its source, time, size and file details; open it with **Open selected**, double-click, Enter or the right-click menu. **Open file…** lets you browse or type a full path. **Delete…** (or the Delete key) moves the selected recording to the Recycle Bin after confirmation; notes and saved file copies are kept. Source and time in the list are read from the filename; open a recording to see its first event time and any gaps or storage errors.

Every recording has the same sections: **Overview**, **Activity & investigations**, **Transactions**, **Raw events** and **File requests**. Sections that don't apply stay visible but disabled, with an explanation. Opening a proxy recording analyzes its commands in the background to fill the overview; **Cancel** beside the status line stops it. File requests are available for proxy recordings, not portable archives. If a recording has gaps, a storage error or wasn't stopped normally, use **View raw events** to see everything that was saved. For portable archives from a real console, **Analyze traffic…** opens the command analysis; **← Portable archive** returns to the archive.

Activity shows event counts, outcome counts and the requested operations for the selected investigation. Counts come from the recording; they don't confirm the console changed. Expand **Plain-text report (select and copy)** for the full report. Use **View source events** from Activity or a selected transaction, or **Show request event** from a portable archive transaction. The back link above Raw events returns to your previous selection and filters.

In Transactions and Raw events, resize the details pane with the splitter or use **Hide details / Show details**. Portable archive notes are under **Local notes** in the details pane. Select an event first. Unsaved notes are marked on the tab until you save or discard them.

Select a transaction and choose **Command knowledge** to see its reference entry beside the recording. Search by command, purpose, field or plugin, or choose **Browse all**. **Return to selected request** restores the contextual explanation. The **Reference** tab groups entries by XBDM, XDRPC and JRPC2. **Clear search** restores the full catalog. Open **Reply codes** in Reference or Help for the [offline guide](PROTOCOL_EVIDENCE.md).

The guide opens on **Reply codes**. Switch to **Plugins** for differences between handlers. Choose **Close** or press Escape to return to your selection.

### XBDM and RPC plugins

The reference covers 63 commands from one Xbox 360 XBDM build. Other builds can differ. Search for `consolefeatures` to compare the native capability query with JRPC2 operations. Search for `JRPC2 type=13` to find the kernel build query. Each operation appears once. The inspector shows the exact request when it matches a known pattern, or identifies the operation from its version, type and argument structure. If the preview is incomplete or ambiguous, the app shows the general verb reference.

XDRPC includes JRPC2 and can add a separate `rpc` command. A reference entry explains the request even when Bridge cannot decode the binary transfer that follows. Use **Raw events** to inspect the recorded bytes. A reply alone cannot establish what ran on the console.

The older JRPC build reviewed here uses a separate TCP listener on port 1409. Direct connections to it bypass a bridge configured for XBDM on port 730. The reviewed RPC and XRPC builds use memory buffers. Ordinary memory requests alone cannot identify either plugin.

## Recordings, archives and saved files

The library lists the 200 most recently modified recordings in each of the captures and sessions folders. Use **Open file…** for older recordings. The date shown for a standard journal comes from its filename.

- **Proxy recordings.** **Raw events** shows every recorded event. **Transactions** lists the requests and replies and offers **Export command coverage…** for command counts. If part of a connection can't be read, open **Connections that couldn't be read** to jump to the raw event where reading stopped. The list shows the first 100 and the total count. Raw events stays available for the whole recording. Older simulator recordings still show their overview, activity, raw events and file requests.
- **Portable JSON archives.** Use **Raw events**, **Transactions** and **Activity & investigations**. Notes and **Export copy** work on archives. Archives from a real console also offer **Analyze traffic…**. In **Recordings**, **Save as portable archive…** saves the last stopped recording as an archive, if it is small enough.
- **File requests and saved copies.** In a proxy recording, **File requests** lists uploads, downloads, renames, file and folder deletions, and their replies. Its search covers only the rows on the current page. Select a request and choose **View in Saved files** to see its saved copy. For an upload or download, Saved files selects the matching transfer when a copy exists. **Back to file requests** returns to the same page and selection. You can also open **Saved files** directly and choose a recording with saved copies. Select a transfer, then a copy, to see its size and SHA-256 or to export it. Stopping a capture saves copies automatically, within size limits. From a recording, **Save local copy** saves a single request, and **Scan for unsaved transfers** tries the automatic pass again.
- **Storage.** **Settings** shows the **Active storage** location and the location saved for next launch; if they match, it says so without repeating the path. The custom-folder controls appear only when Custom local folder is selected. Choose default, portable or custom storage, select **Save for next launch**, and restart XBDM Bridge. Existing files are not moved. Use **Settings → Open data folder** to open the current location, or **Recordings → Open file…** to open a recording from an older location. Notes and saved files use the current location. Keep recordings and saved files private.

## Command line

Use the CLI to capture a session, inspect saved recordings, manage file copies and notes, search the command reference and change the storage setting.

On Windows, in a published folder, run `XbdmBridge.Cli.exe` next to `XbdmBridge.App.exe`. From a source checkout, use `dotnet run --project src/XbdmBridge.Cli -c Release -- <command>`. Run `--help` for every command and option, and `--version` for the version.

On Linux x64, extract the entire CLI archive and run `./XbdmBridge.Cli` from the extracted folder. The default root is `$XDG_DATA_HOME/XbdmBridge` or `~/.local/share/XbdmBridge` when unset. Use `storage show .` or `storage set . custom "$HOME/recordings"` from the CLI folder to inspect or change its setting. The setting lives in `storage.local.json` beside the executable. Use `--root FOLDER` to override it for one command.

```sh
./XbdmBridge.Cli recordings
./XbdmBridge.Cli practice
printf 'Paste the practice recording path: '
IFS= read -r recording
./XbdmBridge.Cli activity "$recording" --investigation 1
./XbdmBridge.Cli export-archive "$recording" practice-copy.json
```

On Windows, in a published folder the CLI uses the same storage as the desktop app, the **Active storage** location in **Settings**, so it sees the same recordings. It reads the app's storage setting from the folder it is in, so keep the two programs together. `recordings` prints the folder in use. To use another folder, pass `--root FOLDER`; `--root .` uses the current folder. From a source checkout, both programs use the default storage unless you changed the app's storage setting; in that case pass the **Active storage** path as `--root`. The examples below use a published folder in PowerShell:

```powershell
.\XbdmBridge.Cli.exe recordings
.\XbdmBridge.Cli.exe overview <recording file>
.\XbdmBridge.Cli.exe activity <recording file> --investigation 1
.\XbdmBridge.Cli.exe transactions <recording file> --take 20
.\XbdmBridge.Cli.exe file-requests <recording file>
.\XbdmBridge.Cli.exe --root D:\OtherRecordings recordings
```

`recordings` prints each recording's full path. Pass that path to the other commands. Without `--investigation`, `activity` lists the investigations and summarizes the whole recording. `transactions`, `events` and `timeline` show one page at a time (up to 100 or 200 rows). Use `--skip` and `--take` to move through longer recordings. For portable proxy archives, you can use `transactions` and `events`. For older simulator archives, use `timeline`. Use `notes` and `note` for local archive notes.

To practice without a console, run `practice`: it saves the same made-up recording as **Help → Open practice recording** and prints its path. Then try `activity <path> --investigation 1`.

### Capture from the command line

Specify the target each time you start a foreground capture. The example uses a loopback mock listening on port 7310. For a console, supply its private IPv4 address with `--target`. Both `--target-port` and the local `--port` default to 730. Set the local port to 0 to let the operating system choose an available port. Use `--connections` to set the limit from 1 to 64 (default 16).

```powershell
.\XbdmBridge.Cli.exe capture --target 127.0.0.1 --target-port 7310 --port 0 --json
```

On Linux, run the same capture against the loopback mock.

```sh
./XbdmBridge.Cli capture --target 127.0.0.1 --target-port 7310 --port 0 --json
```

Wait for `ready`, point your tool at its `listener`, then send one line at a time to the same process on standard input. For an agent, keep the input pipe open and read each acknowledgement before moving on. For a terminal, omit `--json` for text output.

1. Enter `begin "Idle baseline"` and wait while the tool is idle. Enter `finish`.
2. Enter `begin "Read version"`, perform the action in the tool, then enter `finish`.
3. Enter `stop` and wait for `stopped`. Ctrl+C or closing standard input also stops capture. On Linux, SIGTERM requests the same orderly shutdown. If an investigation is open, the journal records it as unfinished.

With `--json`, output is one `xbdmbridge.capture.v1` object per line. The `type` identifies the message.

- `ready` gives the session ID, local listener, port, connection limit and journal `path`. The relay connects upstream when a client connects.
- `begin` and `finish` include the investigation number, name and marker coordinates. Names can have up to 128 printable characters. Finish each investigation before starting the next. The CLI allows 200 per capture.
- `error` reports a rejected control line. Correct the command in the same process. Startup failures use standard error and exit code 1.
- `stopped` gives the path, stop reason, investigation list, refusal count, retained event and byte counts, gaps, storage error and finalization status. `complete` covers journal health. Check the individual `finished` flags and the offline decoder warnings too. A recording fault or gap gives exit code 1.

Pass the stopped journal's `path` to `transactions` with the desired `--investigation` number. CLI capture stores the journal in `captures-local`. Use `retain-all` or `save-file` later for separate transfer copies.

### Find recordings and investigations with JSON

Use `recordings --json` for `xbdmbridge.recordings.v1`. Each row gives the full `path`, display name, source hint and UTC timestamps. The catalog uses filenames for hints and reports `truncated` if it reached its per-folder limit.

Use `activity RECORDING --json` for `xbdmbridge.activity.v1`. The `investigations` list includes the whole recording as number 0. Each row includes the name, event interval and finish state. `summary` covers the selected number, including command counts, first request sequences and decoded outcomes where available. Use `--investigation N` to select a named interval. Check `coverage` and `warnings` for missing evidence or incomplete decoding.

### Search proxy transactions

Use `transactions` on a stopped proxy journal or a portable proxy archive. The practice recording uses the older simulator format, so use `timeline --transactions` for that sample. The following PowerShell examples use a synthetic proxy recording.

```powershell
$recording = 'demo.jsonl'
.\XbdmBridge.Cli.exe activity $recording
.\XbdmBridge.Cli.exe transactions $recording --investigation 1 --address 0x1003 --json
.\XbdmBridge.Cli.exe transactions $recording --command setmem --argument data=ABCD --status 200
.\XbdmBridge.Cli.exe transactions $recording --path 'Hdd:\Demo Files' --json
```

All filters must match before paging. Each call scans the recording and returns up to 100 matches by default, or 1–200 with `--take`. Rows follow decoder emission order. To follow request order within a page, sort by request sequence and then stream offset.

- `--investigation N` uses the number from `activity`. Zero selects the whole recording. The first byte of the request determines membership, even if the reply arrives later. `--marker TEXT` matches the request's marker label or `#N` for its event sequence.
- `--command TEXT` matches part of the command name. `--connection GUID` selects one full connection ID. `--status N` matches the recorded reply code, including the terminal code when an upload reaches it. Check the outcome for partial replies.
- `--argument NAME` matches a flag or named argument. `--argument NAME=VALUE` matches the exact, case-sensitive value after removing XBDM quoting. Names are case-insensitive. Argument filters inspect the full decoded request, including text beyond the preview.
- `--address ADDRESS` matches a byte inside the requested range of `getmem`, `getmemex` or `setmem`. Use decimal or `0x` hexadecimal. The range starts at `addr` and spans `length` bytes for reads or the number of hex byte pairs in `data` for writes. A match describes a request, even when the reply reports an error.
- `--path TEXT` searches console paths in file and directory requests, including either side of a rename. Command, marker and path text searches ignore case. Paths are compared as recorded.

**Keep JSON private.** `--json` prints one `xbdmbridge.transactions.v1` object with private request, reply and binary previews. Errors return exit code 1 with a diagnostic on standard error. A successful query can have zero matches or incomplete evidence.

- `page.matchingCount` counts decoded matches across the recording. Pass `page.nextSkip` to `--skip` with the same filters until it is null.
- `coverage.complete` is true when `warnings` is empty. Coverage includes recording-wide gaps, missing footers, storage faults, decoder stops, unresolved requests and unconfirmed forwarding. `coverage.unparsedRequests` counts candidates skipped because the arguments or requested memory range could not be parsed. Portable archives lack a journal footer. An unfinished selected investigation also produces a warning.
- Each row identifies its connection and the request and response start and end event sequences. Offsets count bytes from the start of the corresponding direction on that connection. Use `events RECORDING --from N --to N --detail` to inspect an original event. A missing response is null. Text previews hold up to 1,024 characters and `binaryPreviewHex` holds up to 64 payload bytes. Check the truncation flags and the outcome before interpreting them.

For a changing game value, compare the requests covering its address across a baseline and an action. A write request and a later read can show what the tool asked for and what the console returned. Game code can also change memory without generating any XBDM traffic.

### Read exact bytes from a recording

`events RECORDING --json` returns `xbdmbridge.events.v1` with event coordinates, connection, direction, timestamps, marker, summary and the same paging fields as `transactions`. Add `--detail` to include the full event detail and raw hex. Raw event coverage describes the journal independently of command decoding.

To verify a request or reply, use the transaction's `connection` and the corresponding `offset` and `bytes` fields. This example reads the first matching request, even if it spans multiple events or shares an event with other commands.

```powershell
$result = .\XbdmBridge.Cli.exe transactions $recording --investigation 2 --take 1 --json | ConvertFrom-Json
$row = $result.rows[0]
.\XbdmBridge.Cli.exe events $recording --connection $row.connection --direction client-to-console --offset $row.request.offset --length $row.request.bytes --json
```

For a recorded reply, use `console-to-client` and the `response` coordinates. The exact range mode returns `xbdmbridge.event-range.v1` with `hex` and a `sources` list of event sequences, stream offsets and lengths. It accepts 1–65,536 bytes per call. Split larger ranges into consecutive calls. An unavailable or ambiguous range exits 1 without returning partial bytes. Use this mode separately from event paging, filters and `--detail`. Keep these bytes private.

Run `retain-all <recording file>` for the same bounded scan as **Stop & review**. It returns exit code 1 if the scan fails, stops early, or reaches a limit. Check the summary for copies already saved and connections the decoder couldn't read. Use `save-file <recording file> <request sequence>` for one transfer, adding its request offset when several transfers start in the same event.

Commands that copy private data out of storage ask you to confirm: `export-retained` always needs `--confirm-private`, and `export-archive` needs it for archives from a real console. Neither overwrites an existing file. `commands getmem` searches the command reference, and `explain "getmem addr=0x82000000 length=4"` explains one request line.

Use **Help** for guide topics and offline practice, and **Reference** for the command catalog. Selecting a tab in the top bar returns to where you left it. The status bar at the bottom shows the capture state on every tab. Use **Refresh** in Recordings or Saved files to rescan local files. See [Transport](TRANSPORT.md) for listener and recording behavior.
