using System.Text;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

/// <summary>A finalized proxy journal built from synthetic bytes, shared by offline reader tests.</summary>
internal sealed class ProxyTestJournal : IDisposable
{
    internal static byte[] FileDownloadFrame(byte[] payload)
    {
        ReadOnlySpan<byte> status = "203- binary response follows\r\n"u8;
        byte[] result = new byte[status.Length + 4 + payload.Length];
        status.CopyTo(result);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(status.Length), payload.Length);
        payload.CopyTo(result, status.Length + 4);
        return result;
    }

        public string DirectoryPath { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xbdmbridge-reader-" + Guid.NewGuid().ToString("N"));
        private readonly ResearchCapture _capture;
        private readonly ConnectionId _connection = ConnectionId.New();
        private long _in, _out;
        private bool _closed;
        public string Path => _capture.Usage.JournalPath!;

        public ProxyTestJournal()
        {
            _capture = new ResearchCapture(new TransportLimits(), DirectoryPath);
            Assert.True(_capture.Event(default, "proxy-session"));
            Assert.True(_capture.Event(_connection, "connected"));
            Assert.True(_capture.Event(_connection, "proxy-upstream-connected"));
        }

        public void Send(bool inbound, ReadOnlySpan<byte> bytes)
        {
            long offset = inbound ? _in : _out;
            string label = inbound ? "proxy client-to-console" : "proxy console-to-client";
            Assert.True(_capture.Raw(_connection, inbound ? TrafficDirection.ClientToSimulator :
                TrafficDirection.SimulatorToClient, offset, bytes, detail: label));
            Assert.True(_capture.Event(_connection, "proxy-forwarded", detail: $"{label}; offset={offset}; length={bytes.Length}"));
            if (inbound) _in += bytes.Length; else _out += bytes.Length;
        }

        public void Mark(string label) => Assert.True(_capture.Mark(label));

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            Assert.True(_capture.Event(_connection, "closed"));
            _capture.CompleteJournal();
        }

        public void SaveLegacy(string path) => SessionArchive.SaveNew(path, _capture.SnapshotSession());

        public ProxyDiscoveryReport Finish() { Close(); return ProxyDiscovery.Analyze(Path); }

        public void Dispose()
        {
            Close();
            Directory.Delete(DirectoryPath, recursive: true);
        }
}
