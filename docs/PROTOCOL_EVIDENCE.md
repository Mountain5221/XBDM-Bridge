# Reply codes and sources

## Reply codes

### 200 · Single status line

Read the text after the number. A plugin can report an error in a reply such as 200- error=Version mismatch, expected 2 but got 1. Bridge can label this a Framed response because it found the end of the reply. Check the requested version and the plugin's message.

### 201 · Connection greeting

The monitor greets the client before the first request. Look for this line at the start of the connection.

### 202 · Multiline text

Look for a line containing only a period. It marks the end of the reply, even when the list is empty.

### 203 · Binary data

Check the payload length against the command's framing. For getfile, the first four bytes give the little-endian length. For getmemex, each chunk has a two-byte header. For screenshot, the metadata line gives the framebuffer size.

### 204 · Ready for client data

For sendfile, compare the declared length with the uploaded bytes and look for a final status. The destination can change before the upload finishes.

### 205 · Notification channel

The connection switches to notifications. Look for later events on that connection. A separate channel can carry notifications outside the recording.

### 400–599 · Error replies

Bridge marks these statuses as Error response. Check the command and the reply text together. For an upload, look for the status after the data as well as the initial reply.

### 400 · Bad parameter

If the reply says bad parameter, compare the request fields with the command's Reference entry. Check for missing values and malformed arguments.

### 404 · Unmapped memory on setmem

Check the reported byte count. A reply such as 404- set 0 bytes reports that no bytes were written. A larger count can indicate a partial write.

### 414 · Access denied on upload

Look for 414- access denied before the transfer or in the final reply. Compare the recorded byte count with the declared length to see how far the exchange progressed.

### Checking the recording

Check the direction, connection, byte range, gaps and storage errors. A successful local send alone cannot establish peer receipt. When Bridge loses a message boundary, use Raw events for the remaining bytes.

## Plugins

### Monitor and plugin differences

XBDM exposes 63 verbs in the reviewed build. A bare consolefeatures query reports debugging capabilities and may include a RAM flag.

JRPC2 v2 uses consolefeatures for extension requests and passes bare queries to the native handler. A separate hook can restrict selected getfile downloads.

XDRPC includes JRPC2. Two supported XBDM layouts also install a separate rpc handler with version 4. The development-kit branch shows only the JRPC2 hook. Bridge preserves unsupported binary exchanges in Raw events.

An older JRPC sample listens on port 1409. Its greeting mentions JRPC2. Direct connections to that listener bypass a bridge configured for port 730.

RPC and XRPC samples watch a memory buffer. Their workers have no separate XBDM verb registration in the reviewed samples. Ordinary memory requests alone cannot identify a plugin.

### JRPC2 operations

Types 0 through 8 select a result format. In order, these are no return value, integer, string, floating-point number, byte, integer array, floating-point array, byte array and 64-bit integer. A buf_addr follow-up checks a pending result. Match it to the earlier exchange on the same connection.

Types 9 through 18 select specific operations. In order, these are function lookup, CPU-key query, shutdown, notification, kernel build, LED settings, temperature, current title ID, motherboard family and conditional memory update registration.

The dispatcher uses type 9 for lookup. Some client enums and a return helper also use 9 for a 64-bit array. Bridge requires the lookup argument shape before identifying the operation.

The published temperature handler reads the same field for selectors 0 and 1. The two reviewed JRPC2 samples differ in six instructions in that handler. Physical sensor mapping remains unverified.

## Sources

The Reference tab and CLI explain describe requests from the reviewed monitor and plugins. Other builds can behave differently. A truncated preview, unknown version or ambiguous argument list falls back to the verb. The decoder determines message boundaries independently.

### Source locations

The reviewed XBDM sample 94a9b2ac has 63 commands. Its dispatcher is at 0x9101ABF8 and its native feature handler is at 0x9100B820. The handler name in each entry identifies the relevant function.

The JRPC2 plugin handles versioned requests and hooks file downloads. The reviewed samples b8e28591 and d8d520b9 have the request handler at 0x9190DA30 and file hook at 0x9190AC68.

The XDRPC plugin handles rpc setup and selects hooks based on the monitor layout.

The older JRPC sample f41581d9 has listener setup at 0x91175408 and a connection handler at 0x9117A1C0. The RPC sample 84bc49f0 and XRPC sample 11fc1d49 have worker loops at 0x91C06B58 and 0x91C06A48 respectively. These are static observations. Sample identifiers are SHA-256 prefixes.

### Historical recordings

Practice recordings and historical simulator journals have their own source labels. Their replies describe those sessions. The old evidence IDs remain search aliases. The repository's historical notes document the original examples and their limits.

## Historical search aliases

| Catalog IDs | What the entry describes | Limit |
| --- | --- | --- |
| E-012 through E-022 | Extension examples including E-017, E-018, E-019, E-020, E-021 and E-022 | Exact fixture matches only. Synthetic replies establish neither device identity nor sensor mapping. |
| E-025 | Version and name queries | Identity text may be synthetic. |
| E-026, E-034 | Drive and module listings | An inventory describes one response, with no guarantee of a fixed layout. |
| E-027, E-028 | Directory entries, attributes, space and file downloads | A request alone gives no proof of transfer. |
| E-031, E-032 | Screenshot replies and connection closure | Check binary completeness and any recorded close separately. |
| E-033 | Memory read replies | A requested range may be incomplete. |
| E-037 | Execution state labels | Historical simulator state describes that simulation only. |
| E-039, E-040, E-041 | Thread listings, thread information and register context | Missing fields remain unknown. |
| E-043, E-044 | Memory write status and readback | A status alone cannot establish a later value. |
| E-045 | File uploads | Compare requested, recorded and retained lengths. |
| E-2026-12-04-clock | Clock queries and updates | Keep connection closure separate from the status. |
| E-2026-12-04-rename | Rename requests | Check the reply before claiming success. |
| E-2026-12-24-devkit | Console type and game (title) address queries | From reference documentation, header declarations and third-party source. Not observed on a development kit. |

The historical delete example describes a simulated filesystem. The bridge does not run that simulator. Older recordings can contain synthetic events, which must remain distinguishable from upstream traffic.

## Checking a change

Use the catalog tests in CommandKnowledgeTests.cs and the synthetic framing examples in ProxyDiscoveryTests.cs. Document the source, version, locator and limitations of new interpretations. Distinguish synthetic results, observed bytes and independently confirmed effects. The relay forwards traffic independently of the catalog.
