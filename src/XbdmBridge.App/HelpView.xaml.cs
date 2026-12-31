using System.Windows;
using System.Windows.Controls;

namespace XbdmBridge.App;

public partial class HelpView : UserControl
{
    internal event EventHandler? PracticeRequested;

    internal void SetPracticeBusy(bool busy)
    {
        PracticeButton.IsEnabled = !busy;
        if (busy) PracticeMessage.Text = "";
    }

    internal void SetPracticeMessage(string message) => PracticeMessage.Text = message;

    private void OpenPractice(object sender, RoutedEventArgs e) => PracticeRequested?.Invoke(this, EventArgs.Empty);

    private void OpenGuide(object sender, RoutedEventArgs e) => ReferenceGuideDialog.Open(this);

    private sealed record HelpTopic(string Title, string[] Paragraphs);

    private static readonly HelpTopic[] GuideTopics =
    [
        new("Practice with a saved recording", ["Open Help → Open practice recording. This saves and opens a small made-up recording without starting a capture. In Activity & investigations, select Read console information and choose View source events. Compare the four requests in that investigation with the startup and goodbye around it. Look at getmem and its 01020304 reply, then at practice_unknown, which got an error reply. The bytes are made up for learning."]),
        new("Record a session", ["In Capture, enter your console's IPv4 address and port, or a loopback mock for testing. Start capture connects only to the address shown. Setup problems appear beside the fields. When the app shows Waiting for Xbox tool, connect your tool to the local address on 127.0.0.1. The local port defaults to 730; use 0 to pick a free port, then copy the address after starting. A connected tool can change the real console.", "Wait a few seconds after your tool connects. Enter an investigation name, choose Begin investigation, do one action in your tool, and choose Finish investigation. Stop & review stops the capture and opens the recording at the latest investigation, or the whole recording when there are none. Before review, the app saves copies of any file transfers; choose Stop saving files to end that early, or clear Save copies of transferred files when capture stops to skip it every time. If the app cannot save your choice, verify it after restarting. The recording still contains the transferred bytes. Background traffic can overlap your action, so check the console itself to confirm a change."]),
        new("Development kits", ["Development kits use the same port as other Xbox 360 consoles, 730, so no special mode is needed. This has not been tested on a real development kit.", "Enter the kit's debug IP address, not its game (title) address. The kit's launcher shows it under Network Settings → Debug Configuration. It must be a private IPv4 address.", "Point your tool at 127.0.0.1 by address. Finding consoles by name or by scanning the network does not go through the bridge. If the kit is locked, your tool still has to sign in, and the bridge may not be able to decode what follows."]),
        new("Find and open recordings", ["Search Recordings by name, source or UTC date. The library lists the 200 most recently modified recordings per folder. Use Open file… for older recordings. The list shows the start time from standard recording filenames, or the file's modified time for other files. Filter by source; select a row to see its details, then choose Open selected, double-click or press Enter. Delete… moves the selected recording to the Recycle Bin after confirmation; notes and saved file copies are kept. An opened recording shows its source, first event time, and any gaps or storage errors.", "If a recording has gaps, a storage error or wasn't stopped normally, use View raw events to see everything that was saved.", "Use View source events from an investigation or transaction, or Show request event from a portable archive transaction. The back link above Raw events returns to your previous selection and filters."]),
        new("Proxy recordings", ["Raw events shows every recorded event. For proxy recordings, commands are analyzed when the recording opens; Transactions lists them and offers Export command coverage. If a request or reply line ends early, use Connections that couldn't be read to see its first fragment in Raw events. Older simulator recordings still show their overview, activity, raw events and file requests."]),
        new("Portable JSON archives", ["Use Raw events, Transactions, and Activity & investigations. Notes and Export copy work on archives. Archives from a real console also offer Analyze traffic. In Recordings, Save as portable archive… saves the last stopped recording as an archive, if it is small enough."]),
        new("File requests and saved copies", ["File requests in a proxy recording lists the file operations your tool asked for. Select a request and choose View in Saved files to see its saved copy. An upload or download selects the matching transfer when a copy exists. Back to file requests returns to the same page and selection.", "Choose Saved files in the top bar to browse recordings with saved copies. Select a transfer and choose a copy to see where it came from, its size and SHA-256, or to export it. Stopping a capture saves copies automatically, within size limits. Save local copy saves a single request. Scan for unsaved transfers checks beyond the first page and skips saved copies. Each pass allows 15 seconds and 16 new attempts on journals up to 64 MiB."]),
        new("Storage", ["Recordings shows where recordings are stored. Settings → Open data folder opens it in Explorer. Choose default, portable or custom storage in Settings, save it, then restart. The location changes only after a restart, and existing files are not moved. Use Open file… to open a recording from an older location. Notes and saved files use the current location. Keep recordings and saved files private."]),
        new("Command line", ["The CLI does everything this app does with saved recordings: list and open them, read activity, transactions, raw events and file requests, manage saved files and archive notes, and search the command reference. For foreground capture, use capture --target with the console's private IPv4 address or a loopback address. Enter begin NAME, finish and stop on standard input. Use --json for machine-readable output.", "In a published folder, run XbdmBridge.Cli.exe next to this app. From a source checkout, use dotnet run --project src/XbdmBridge.Cli -c Release -- followed by a command. Run --help for every command and option.", "In a published folder the CLI uses this app's storage, the Active storage location in Settings, so it sees the same recordings. Use --root to choose another folder, or --root . for the current folder. Start with recordings, which prints each recording's full path, then pass a path to overview, activity, transactions or file-requests.", "Exports of private data need --confirm-private and never overwrite an existing file. The getting-started guide has examples."]),
        new("Command knowledge", ["Select a transaction and choose Command knowledge to see its reviewed entry alongside the recording. Reference has the same catalog. In the recording inspector, Return to selected request restores the contextual explanation after browsing.",
            "Search by command, purpose, field or plugin. Search for consolefeatures to compare the native XBDM query with JRPC2 operations. Exact matches and recognized request shapes share the same explanation. An incomplete or ambiguous request gets the general verb explanation. Open Reply codes for the offline guide.",
            "XDRPC includes JRPC2 and can add the rpc command. If Bridge cannot decode a binary exchange, inspect Raw events. A direct connection to the older JRPC listener bypasses the XBDM bridge. Ordinary memory requests alone cannot identify RPC or XRPC."])
    ];

    public HelpView()
    {
        InitializeComponent();
        VersionText.Text = AppVersion.Describe();
        Topics.ItemsSource = GuideTopics;
        Topics.SelectedIndex = 0;
    }

    private void TopicSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Guide is null || Topics.SelectedItem is not HelpTopic topic) return;
        var document = ResearchDocument.Create(this);
        document.MaxPageWidth = 720;
        ResearchDocument.Heading(document, topic.Title, 22);
        foreach (var paragraph in topic.Paragraphs)
            ResearchDocument.Paragraph(document, paragraph);
        Guide.Document = document;
    }
}
