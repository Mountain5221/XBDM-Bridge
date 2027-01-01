## What's new in XBDM Bridge 1.4.0

- **Linux x64 CLI.** Use foreground capture, offline analysis, notes and file retention on glibc-based Linux. The self-contained tar.gz includes .NET 10. Extract the whole folder and run `./XbdmBridge.Cli --help`.
- **Linux storage and exports.** The CLI creates its data folder on first use under `$XDG_DATA_HOME/XbdmBridge` or `~/.local/share/XbdmBridge`. New research directories and files use owner-only permissions. You can export archives and retained files to Linux paths.
- **Orderly shutdown on Linux.** SIGTERM now requests the same shutdown as Ctrl+C. The CLI closes the journal and reports whether capture completed, even with standard input open.
