# Architecture

XBDM Bridge is a proxy that sits between an existing Xbox 360 tool and a console, records both directions of the XBDM traffic, and reads those recordings offline. This page describes the system as built.

## Projects

| Project | Target | Responsibility |
| --- | --- | --- |
| `XbdmBridge.Core` | `net10.0` | Typed IDs, traffic metadata, loopback listener options, research paths, storage choice and capture catalog discovery. No project dependencies. |
| `XbdmBridge.Server` | `net10.0` | The relay, the capture recorder and journal, and every offline reader and analysis. References Core. No WPF, COM or SDK dependency. |
| `XbdmBridge.Cli` | `net10.0` | Foreground capture and offline commands using the same Server code as the desktop. Commands use `--root`, the storage choice beside the CLI or the per-user default. Text output neutralizes control characters. JSON output escapes them. Private exports require `--confirm-private`. The former `serve` command is retired and exits 1. |
| `XbdmBridge.App` | `net10.0-windows` | The WPF desktop app. Uses Server; keeps sockets and wire framing out of UI code. |
| `XbdmBridge.Tests` | `net10.0` | xUnit tests for Core, Server and CLI, using synthetic data and loopback sockets only. |
| `XbdmBridge.App.Tests` | `net10.0-windows` | xUnit tests for desktop logic: capture lifecycle, setup validation, preferences, row formatting, deletion eligibility and error reporting, using temporary folders and loopback sockets only. No windows are shown. |

The CLI supports Windows x64 and glibc-based Linux x64. The desktop app requires Windows. Both use the same Core and Server projects.

## Relay

`CaptureProxy` listens on loopback only and forwards each accepted client to one explicitly selected target: a private IPv4 console address (10/8, 172.16/12, 192.168/16) or a loopback mock on a different port. The desktop app uses the address shown in **Capture**. The CLI requires --target for each start. An incoming client triggers the upstream connection.

Two bounded byte pumps per connection move bytes unchanged in each direction. Received bytes are recorded before they are forwarded, and successful sends are recorded separately. Half-close, cancellation, connection limits and deterministic teardown are preserved. The relay never consults a decoder, parser or command catalog, so unknown commands and opaque binary traffic pass through untouched.

The CLI reads investigation controls from standard input. It uses the same markers as the desktop and obtains their sequence numbers under the recorder lock. On Linux, SIGTERM uses the same cancellation path as Ctrl+C. Shutdown waits for the relay to stop and the journal to close before reporting finalization. CLI transfer copies use explicit retention commands.

## Recording

After the listener binds, `ResearchCapture` opens the journal and records the session event before the proxy accepts clients. It keeps a bounded in-memory ring for the live view and writes every event to an append-only JSONL journal (`xbdmbridge-proxy-journal`, schema 1) under the research root's `captures-local` folder. An orderly stop writes a footer with retained events, raw bytes, lost events and any storage error, so incomplete or failed recordings stay identifiable. Lost events and storage faults are reported, never hidden.

The reader also accepts `xbdmbridge-simulator-journal` and portable schema-1 JSON archives. It preserves source coordinates and historical injection provenance.

## Offline analysis

All analysis reads stopped recordings and never touches the network.

- **Readers.** `ProxyJournalReader` streams and validates JSONL journals with bounded buffers. `ProxyCaptureReader` dispatches between journals and portable archives.
- **Discovery.** `ProxyDiscovery` rebuilds request/response transactions per connection for the framing families that recorded evidence supports. When the next boundary cannot be established it stops interpreting that stream and reports where, leaving the raw events available.
- **Views over the evidence.** Paged transactions, raw events with filters, capture search, activity summaries, overview counts, recorded command comparison and an allowlisted coverage export are separate bounded projections over the same readers.
- **Transaction queries.** The CLI shares the transaction decoder with the desktop. Filters inspect the bounded request line before the decoder emits a preview. An investigation query first resolves the same event interval as Activity, then checks the journal summary again after decoding. The CLI projects the selected page into versioned JSON on request.
- **Raw ranges.** The event reader validates the recording and selects an exact interval from one connection and direction. It returns up to 65,536 bytes with their source event slices, including bytes split across events or located between other requests.
- **Reference.** `CommandReference` is an offline catalog of command explanations used by the Reference workspace and the recording inspector. It never affects the relay.

## Retained files

After a desktop capture stops, and unless the user turned file copies off, `AutomaticFileRetention` can extract GETFILE downloads and SENDFILE uploads from the recording into `captures-local/retained-downloads`. Each artifact keeps its session, connection, remote path, direction, length, hash, source range and completeness. Partial transfers stay labeled partial. `RetainedFileCatalog` and `FileTransferExplorer` read these artifacts back. Payloads are untrusted, never executed, and leave the machine only through an explicit local export.

## Desktop app

`MainWindow` hosts six workspaces with top navigation: Capture, Recordings, Saved files (`RetainedFilesView`), Reference, Help and Settings.

- **Capture** validates setup, starts and stops `CaptureProxy` through `LiveTrafficViewModel`, shows live traffic and recorder health, and hands the just-stopped journal to Recordings.
- **Recordings** lists journals and archives, opens a recording workspace with overview, transactions, raw events, file requests and local notes, and links each result back to its source events.
- **Saved files** groups saved copies by recording and source request and owns inspection and export.
- **Reference** and **Help** present the offline command catalog and fixed help topics. Help can open an inert practice recording.
- **Settings** chooses the research root for the next launch: default, portable or a custom absolute folder.

Long reads run off the UI thread with cancellation and stale-result guards. Notes are stored under the research root's `data/session-annotations` folder.

## Local data

The research root holds `references-local`, `captures-local`, `sessions-local`, `profiles-local` and `data`. The Windows default root is `%LOCALAPPDATA%\XbdmBridge`. On Linux the CLI uses `$XDG_DATA_HOME/XbdmBridge` or `~/.local/share/XbdmBridge`. New Linux research directories and files use owner-only permissions at creation. On Windows, the saved capture address, file copy choice and error records live in the same per-user folder. Earlier versions used the repository folder when running from a checkout, recognized by `XbdmBridge.slnx`. With default storage, the app and CLI point to data left there but never move it. These folders contain private evidence. Git ignores them if they are inside the checkout. Recordings, notes, paths and artifacts are treated as untrusted input, and console paths are never used as host paths.
