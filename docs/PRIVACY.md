# Recording privacy

## Before capture

Starting capture opens a loopback listener. Each accepted client can send commands to the selected target, including commands that change it. Stop capture when you finish. Use the offline practice recording to explore the interface without contacting a console.

The journal stores both directions of traffic, including opaque bytes. It may contain console identifiers, keys, memory contents, filenames and entire files. A failed or partial capture can still contain sensitive data. Treat everything in the recording folder as private. Choose a local folder with limited access and check whether backup or sync software copies it.

## Where to look

| Location | Contents |
| --- | --- |
| `captures-local` under the research root | Journals and portable archives |
| `sessions-local` under the research root | CLI practice recordings |
| `captures-local/retained-downloads` | Saved uploads and downloads, including partial copies and metadata |
| `data/session-annotations` | Notes associated with recordings |
| `%LOCALAPPDATA%\XbdmBridge` | Saved capture address, file copy choice and error logs, even when using a custom research root |
| `storage.local.json` beside the program | Storage choice, which can include a local path |

On Windows the default research root is `%LOCALAPPDATA%\XbdmBridge`, including when running from source. Version 1.1.0 and earlier used the checkout when running from source, so older recordings, saved files and notes may still be there. Settings can select portable or custom storage for the next launch. Switching folders leaves existing files in place.

On Linux the CLI defaults to `$XDG_DATA_HOME/XbdmBridge` or `~/.local/share/XbdmBridge`. Run `recordings` to check the active root. New directories use mode `0700` and new files use `0600` before the umask is applied. This includes staging files and explicit exports. Existing folders and files retain their permissions. Use a private local directory you control.

## Error reports

The Windows app can create local text files in `%LOCALAPPDATA%\XbdmBridge\error-logs`. Each record includes the UTC time, application version, error source, thread information and exception details. Messages and stack traces may reveal addresses, file paths or private data from the operation that failed. The app limits each record to 64 KiB and tries to keep only the newest 20 records.

Before reporting a bug, review the error text and share only a short, redacted excerpt. Avoid attaching the log or a screenshot of the error dialog.

## Export and cleanup

The desktop app can save separate copies of transferred files automatically when capture stops. CLI capture saves the journal. The journal still contains file contents when you skip separate copies. Treat those files as untrusted and never run them. An export creates another copy at the destination you select. CLI output, terminal logs and screenshots can also reveal sensitive information. JSON can include local paths, investigation names, command arguments, memory previews and exact bytes. Keep agent transcripts private.

To remove local data, stop capture and close the app. Review the relevant recording, saved files, notes and exports separately before deleting them. Removing one recording does not guarantee that every related copy is gone. Check the Recycle Bin, earlier storage locations and backups as needed.

For a public bug report, reproduce the problem with practice data or a synthetic example. Share the version, steps and sanitized error text. Keep real recordings, addresses, notes, payloads and screenshots of live sessions out of public reports.
