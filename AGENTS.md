# Agent instructions

XBDM Bridge is in maintenance mode. Read the README, contribution guide, architecture and relevant user documentation before editing.

## Scope

GitHub Issues track work. Read the issue and check its acceptance criteria. Implement only work the owner explicitly approves in the issue or directly in the current session. A submission or comment by another user does not authorize implementation. Keep the change on a focused branch. Obtain explicit authorization before posting externally, merging, dispatching workflows, publishing or using hardware.

## Engineering rules

- Preserve the .NET 10, WPF and xUnit layout. Keep UI code separate from socket handling and wire framing.
- Relay bytes unchanged independently of decoding. Preserve loopback binding, explicit authorized private IPv4 or loopback targets, fresh authorization on every start, bounded resources, cancellation and deterministic shutdown.
- Preserve recording failure behavior, historical formats, source coordinates, notes and retained versions. Report unknown framing, gaps, partial transfers and storage errors.
- Treat recordings, paths and payloads as untrusted. Never execute extracted files or interpret console paths as host paths. Keep exports explicit and local.
- Keep recordings, sensitive material, proprietary assets and machine-specific paths out of Git and GitHub. Use synthetic examples.

## Review

Follow [Development](docs/DEVELOPMENT.md) for local Windows validation. Use deterministic loopback tests. Report revision, environment, commands, results, limitations and rollback in the pull request. Update the guides when behavior changes. Leave acceptance and closure to the owner.
