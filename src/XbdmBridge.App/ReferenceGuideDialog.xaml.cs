using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace XbdmBridge.App;

public partial class ReferenceGuideDialog : Window
{
    private ReferenceGuideDialog()
    {
        InitializeComponent();
        using var stream = typeof(ReferenceGuideDialog).Assembly.GetManifestResourceStream("PROTOCOL_EVIDENCE.md")
            ?? throw new InvalidOperationException("The offline reference guide is missing.");
        using var reader = new StreamReader(stream);
        FlowDocument? document = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                // Only the reply and plugin sections belong in the dialog.
                string section = line[3..];
                if (section is not ("Reply codes" or "Plugins")) break;
                document = ResearchDocument.Create(this);
                document.MaxPageWidth = 720;
                Sections.Items.Add(new TabItem
                {
                    Header = section,
                    Content = new FlowDocumentScrollViewer
                    {
                        Document = document,
                        IsToolBarVisible = false,
                        IsSelectionEnabled = true,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                    }
                });
            }
            else if (document is not null && line.StartsWith("### ", StringComparison.Ordinal))
                ResearchDocument.Heading(document, line[4..], 17);
            else if (document is not null && line.Length > 0)
                ResearchDocument.Paragraph(document, line);
        }
        Sections.SelectedIndex = 0;
    }

    internal static void Open(FrameworkElement owner)
    {
        var dialog = new ReferenceGuideDialog { Owner = Window.GetWindow(owner) };
        dialog.ShowDialog();
    }
}
