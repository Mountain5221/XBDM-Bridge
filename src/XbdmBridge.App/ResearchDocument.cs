using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace XbdmBridge.App;

/// <summary>Selectable, local-only formatted prose for the reference and help workspaces.</summary>
internal static class ResearchDocument
{
    public static FlowDocument Create(FrameworkElement owner) => new()
    {
        FontFamily = (FontFamily)owner.FindResource("BodyFont"),
        FontSize = (double)owner.FindResource("BodySize"),
        Foreground = (Brush)owner.FindResource("ShellText"),
        PagePadding = new Thickness(12),
        TextAlignment = TextAlignment.Left
    };

    public static void Heading(FlowDocument document, string text, double size) =>
        document.Blocks.Add(new Paragraph(new Run(text))
        {
            FontSize = size, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8)
        });

    public static void Paragraph(FlowDocument document, string text) =>
        document.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0, 0, 0, 12) });

    public static void Field(FlowDocument document, string label, string text, bool technical = false)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 12) };
        paragraph.Inlines.Add(new Bold(new Run(label)));
        paragraph.Inlines.Add(new LineBreak());
        var value = new Run(text);
        if (technical) value.FontFamily = (FontFamily)Application.Current.FindResource("TechnicalFont");
        paragraph.Inlines.Add(value);
        document.Blocks.Add(paragraph);
    }
}
