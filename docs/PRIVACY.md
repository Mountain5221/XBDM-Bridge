# Recording privacy

## Before capture

Use only a console you are authorized to access or an isolated loopback mock. Starting capture opens a loopback listener. Each accepted client can send commands to the selected target, including commands that change it. Stop capture when you finish. Use the offline practice recording to explore the interface without contacting a console.

The journal stores both directions of traffic, including opaque bytes. It may contain console identifiers, keys, memory contents, filenames and entire files. A failed or partial capture can still contain sensitive data. Treat everything in the recording folder as private. Choose a local folder with limited access and check whether backup or sync software copies it.

## Where to look

| Location | Contents |
| --- | --- |
| `captures-local` under the research root | Journals, portable archives and practice recordings |
| `captures-local/retained-downloads` | Saved uploads and downloads, including partial copies and metadata |
| `data/session-annotations` | Notes associated with recordings |
| `%LOCALAPPDATA%\XbdmBridge` | Saved capture address and error logs, even when using a custom research root |
| `storage.local.json` beside the program | Storage choice, which can include a local path |

The default research root is the checkout when running from source, otherwise `%LOCALAPPDATA%\XbdmBridge`. Settings can select portable or custom storage for the next launch. Switching folders leaves existing files in place.

## Export and cleanup

Stopping capture can save copies of transferred files automatically. Treat those files as untrusted and never run them. An export creates another copy at the destination you select. CLI output, terminal logs and screenshots can also reveal sensitive information.

To remove local data, stop capture and close the app. Review the relevant recording, saved files, notes and exports separately before deleting them. Removing one recording does not guarantee that every related copy is gone. Check the Recycle Bin, earlier storage locations and backups as needed.

For a public bug report, reproduce the problem with practice data or a synthetic example. Share the version, steps and sanitized error text. Keep real recordings, addresses, notes, payloads and screenshots of live sessions out of public reports.
