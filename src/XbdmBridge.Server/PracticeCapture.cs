using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

/// <summary>Versioned, scripted fictional evidence for offline teaching. No sockets, policies, hardware or host writes.</summary>
public static class PracticeCapture
{
    public const string Provenance = PracticeEvidence.ScriptedProvenance;
    public const string Investigation = "Read console information";

    public static ResearchSession Create()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var connection = ConnectionId.New();
        long inbound = 0, outbound = 0;
        void Require(bool retained)
        {
            if (!retained) throw new InvalidOperationException("Practice transcript exceeded capture limits.");
        }
        void Wire(TrafficDirection direction, string text, RequestId? request = null)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            long offset = direction == TrafficDirection.ClientToSimulator ? inbound : outbound;
            Require(capture.Raw(connection, direction, offset, bytes, request));
            if (direction == TrafficDirection.ClientToSimulator) inbound += bytes.Length;
            else outbound += bytes.Length;
        }
        void Exchange(string command, string response)
        {
            var request = RequestId.New();
            Wire(TrafficDirection.ClientToSimulator, command + "\r\n");
            Require(capture.Event(connection, "request", request, command));
            Require(capture.Event(connection, "decision", request, "Scripted offline practice response"));
            Wire(TrafficDirection.SimulatorToClient, response, request);
            Require(capture.Event(connection, "request-sent", request, "Scripted outcome; no network send"));
        }
        Require(capture.Event(default, "simulator-session", detail: Provenance));
        Require(capture.Event(connection, "connected", detail: "Scripted connection"));
        Wire(TrafficDirection.SimulatorToClient, "201- connected\r\n");
        Exchange("dmversion", "200- 2.0.00000.0\r\n");
        var id = Guid.NewGuid();
        Require(capture.Mark(GuidedActivity.StartMarker(id, Investigation)));
        Exchange("dbgname", "200- PRACTICE-XBOX\r\n");
        Exchange("modules", "202- multiline response follows\r\nname=\"practice.xex\" base=0x82000000 size=0x1000\r\n.\r\n");
        Exchange("getmem addr=0x801a9000 length=4", "202- multiline response follows\r\n01020304\r\n.\r\n");
        Exchange("practice_unknown", "400- bad parameter\r\n");
        Require(capture.Mark(GuidedActivity.EndMarker(id)));
        Exchange("bye", "200- OK\r\n");
        Require(capture.Event(connection, "closed", detail: "Scripted closure"));
        return capture.SnapshotSession();
    }
}
