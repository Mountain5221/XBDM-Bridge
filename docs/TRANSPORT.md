# Capture transport

Start live capture from the [desktop app](GETTING_STARTED.md#record-a-session) or [CLI](GETTING_STARTED.md#capture-from-the-command-line). The listener binds loopback, with local port 730 by default or an available port when configured as 0. Choose an explicitly authorized private IPv4 endpoint or an isolated loopback mock. The default connection limit is 16. **Listener settings** and `--connections` allow 1–64 connections.

The proxy pumps preserve bytes in both directions and relay unknown commands without decoding them. Client and console half-closes propagate independently. Journals retain source-received bytes, then record successful socket sends as separate events. Capture limits and storage faults can stop forwarding and cause new connections to be refused. Inspect the stopped journal's gap count, storage status, and any unconfirmed forward ranges before drawing conclusions.

The relay does not depend on the console type. Development kits use the same TCP port, 730; port 731 belongs to the original Xbox. See [Development kits](GETTING_STARTED.md#development-kits) for the address to use and what is untested. UDP console discovery is not relayed.

Offline analysis works on the stored evidence. If a connection ends partway through a request or reply line, the decoder links to the first raw event containing the unfinished line. A partial request without a line ending does not count as a command. Decode failure leaves the raw-event reader available. The reader also supports Bridge simulator journals and portable archives.
