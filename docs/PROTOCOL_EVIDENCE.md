# Reading the command reference

The desktop Reference view and CLI `explain` use the [offline catalog](../src/XbdmBridge.Server/CommandReference.cs) and [JRPC2 request shapes](../src/XbdmBridge.Server/Jrpc2Reference.cs). Its evidence IDs group related interpretations. This index describes their scope. It does not certify hardware behavior or client compatibility.

## Interpreting a recording

Start with the direction, connection and byte range in the raw events. Compare the received bytes with recorded socket sends. A successful local send alone cannot establish peer receipt. Check for gaps and storage errors before interpreting a response. If the next boundary is unknown, keep the remaining bytes undecoded.

The reference identifies a verb, an exact historical fixture or a reviewed request shape. Exact fixtures take priority. A shape can identify a likely operation when the version, type and argument structure agree. A truncated preview, unknown version or ambiguous argument list falls back to the verb. These matches describe the request. The decoder independently determines where each message ends.

## Plugin differences

| Component | What the reviewed sources show | What Bridge can see |
| --- | --- | --- |
| XBDM | The reviewed monitor dispatches 63 verbs. A bare `consolefeatures` query reports debug capabilities and may include a RAM flag. | Requests on the configured TCP listener. Other builds can expose different names and handlers. |
| JRPC2 | The version 2 handler uses `consolefeatures` for extension requests and passes the bare query to the native handler. A separate hook can restrict selected `getfile` downloads. | The same verbs can appear with or without an extension. Inspect the arguments and response. |
| XDRPC | The published plugin includes JRPC2. Two supported XBDM layouts also install a separate `rpc` handler with version 4. The development-kit branch shows only the JRPC2 hook. | A successful `rpc` setup can lead to binary traffic. Bridge preserves the bytes and stops decoding at unsupported framing. |
| JRPC | The older sample starts its own TCP listener on port 1409. Its greeting mentions JRPC2. | A direct connection to that port bypasses a bridge configured for XBDM on port 730. |
| RPC and XRPC | The reviewed samples each run a worker that watches a memory buffer. The static review found no separate XBDM verb registration. | A client using XBDM for memory access can generate ordinary memory requests. Those requests alone cannot identify a plugin. |

The last two rows apply to the reviewed samples. The older JRPC sample (SHA-256 prefix `f41581d9`) has listener setup at `0x91175408` and a connection handler at `0x9117A1C0`. The RPC (`84bc49f0`) and XRPC (`11fc1d49`) samples have worker loops at `0x91C06B58` and `0x91C06A48` respectively. These are static observations, with no hardware validation.

## JRPC2 operation types

The version 2 handler uses types 0 through 8 to select a result format for a general call. Types 9 through 18 select specific operations. The type is separate from the tags inside the argument list.

| Type | Meaning in the reviewed handler |
| --- | --- |
| 0–4 | No return value, integer, string, floating-point number and byte, in order |
| 5–8 | Integer array, floating-point array, byte array and 64-bit integer, in order |
| 9 | Function lookup by module and ordinal |
| 10 | CPU-key query. Treat any reply as sensitive. |
| 11 | Shutdown request |
| 12 | On-screen notification |
| 13 | Kernel build query |
| 14 | LED settings |
| 15 | Temperature query |
| 16 | Current title ID |
| 17 | Motherboard family |
| 18 | Conditional memory update registration |

The request dispatcher handles type 9 as lookup. A return helper and some client enums also label 9 as a 64-bit array. The reference requires the lookup argument shape before assigning that meaning. A `buf_addr` follow-up checks a pending result. Its address alone cannot identify the earlier operation.

The two reviewed JRPC2 samples differ in six instructions in the temperature handler. The published XDRPC source reads the same field for selectors 0 and 1. The historical temperature labels describe client expectations. Physical sensor mapping remains unverified.

## Source locations

- **XBDM-63** uses the [XBLS monitor command table and handlers](https://github.com/g91/XBLS/blob/f29d7291f2b1198193484240d5bf5b8003633210/xblh-17559/Client/XBDM/dmserv.c#L3564-L3630), revision `f29d729`. The 63 names agree with the supplied XBDM sample (SHA-256 prefix `94a9b2ac`), including its dispatcher at `0x9101ABF8` and native feature handler at `0x9100B820`. The [BetterXBDM fork](https://github.com/theaperturecat/BetterXBDM/blob/main/xbdm/dmserv.c) has an additional alias. A command name does not guarantee a working implementation.
- **JRPC2-v2** uses [XeAssert's JRPC2 handler](https://github.com/XeAssert/XDRPC/blob/2f60abdc4356522ecca0827643db2e8684d878bf/XDRPC/XDRPC/JRPC2.h#L383-L679), revision `2f60abd`, and the two supplied JRPC2 samples (`b8e28591` and `d8d520b9`). The request handler is at `0x9190DA30` and the file hook at `0x9190AC68`. The [MemoryEngine360 client](https://github.com/AngryCarrot789/MemoryEngine360/blob/01f9b84a7b9dfe180ad3ad6ca203bf32118ce8f3/Xbox/MemEngine360.Xbox360XBDM/Consoles/Xbdm/Jrpc2FeaturesImpl.cs) illustrates a different kernel-query count marker and pending-result checks. The [client enum](https://github.com/AngryCarrot789/MemoryEngine360/blob/01f9b84a7b9dfe180ad3ad6ca203bf32118ce8f3/MemEngine360/Connections/Features/IFeatureXboxJRPC2.cs#L110-L121) illustrates the type 9 ambiguity.
- **XDRPC-v4** uses [XeAssert's XDRPC source](https://github.com/XeAssert/XDRPC/blob/2f60abdc4356522ecca0827643db2e8684d878bf/XDRPC/XDRPC/XDRPC.cpp), revision `2f60abd`, specifically `HrRemoteProcedureCall` and `PatchXBDMAddresses`. The setup handler can return error text with a success status. A readiness response is only the start of a transfer.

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

Use [catalog tests](../tests/XbdmBridge.Tests/CommandKnowledgeTests.cs) for offline explanations and [discovery tests](../tests/XbdmBridge.Tests/ProxyDiscoveryTests.cs) for synthetic framing examples. Document the source, version, locator and limitations of new interpretations. Distinguish synthetic test results from observed bytes and independently confirmed effects. The [relay](TRANSPORT.md) forwards traffic independently of the catalog.
