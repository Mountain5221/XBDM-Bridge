# Reading the command reference

The desktop Reference view and CLI `explain` use the [offline catalog](../src/XbdmBridge.Server/CommandReference.cs). Its evidence IDs group related interpretations. This index describes their scope. It does not certify hardware behavior or client compatibility.

## Interpreting a recording

Start with the direction, connection and byte range in the raw events. Compare the received bytes with recorded socket sends. A successful local send alone cannot establish peer receipt. Check for gaps and storage errors before interpreting a response. If the next boundary is unknown, keep the remaining bytes undecoded.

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
