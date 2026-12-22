using System.Windows;
using System.Windows.Controls;
using XbdmBridge.Server;

namespace XbdmBridge.App;

public partial class CommandKnowledgeView : UserControl
{
    private bool _settingQuery, _wide, _listVisible = true;
    private GridLength _compactListHeight = new(1, GridUnitType.Star);
    private long? _requestSequence;
    private CommandExplanation? _requestExplanation;

    public CommandKnowledgeView()
    {
        InitializeComponent();
        ShowCatalog();
    }

    internal void UseWideLayout()
    {
        _wide = true;
        BrowseButton.Content = "Clear search";
        ListColumn.Width = new GridLength(2, GridUnitType.Star);
        ListColumn.MinWidth = 160;
        SplitColumn.Width = new GridLength(8);
        DetailColumn.Width = new GridLength(3, GridUnitType.Star);
        DetailColumn.MinWidth = 200;
        ListRow.Height = new GridLength(1, GridUnitType.Star);
        SplitRow.Height = DetailRow.Height = new GridLength(0);
        DetailRow.MinHeight = 0;
        Grid.SetRow(CatalogSplitter, 0);
        Grid.SetColumn(CatalogSplitter, 1);
        CatalogSplitter.ResizeDirection = GridResizeDirection.Columns;
        CatalogSplitter.Width = (double)FindResource("SplitterSize");
        CatalogSplitter.Height = double.NaN;
        CatalogSplitter.HorizontalAlignment = HorizontalAlignment.Center;
        CatalogSplitter.VerticalAlignment = VerticalAlignment.Stretch;
        Grid.SetRow(DetailPanel, 0);
        Grid.SetColumn(DetailPanel, 2);
    }

    internal void ShowTransaction(long requestSequence, CommandExplanation? explanation)
    {
        _requestSequence = requestSequence;
        _requestExplanation = explanation;
        ShowRequest();
    }

    private void ShowRequest()
    {
        ClearQuery();
        KnowledgeResults.ItemsSource = null;
        SetListVisible(false);
        ReturnButton.Visibility = Visibility.Collapsed;
        var match = _requestExplanation switch
        {
            null => "Unreviewed command",
            { ExactRequest: not null } => "Exact reviewed pattern",
            _ => "Verb reference"
        };
        KnowledgeStatus.Text = $"Request #{_requestSequence:N0} · {match}" +
            (_requestExplanation is null ? "" : $" · {_requestExplanation.Verb}");
        RenderDetail(_requestExplanation, "Use the source events to inspect this exchange.");
    }

    internal void ShowCatalog()
    {
        _requestSequence = null;
        _requestExplanation = null;
        ClearQuery();
        RefreshSearch();
    }

    internal void FocusSearch() => KnowledgeSearch.Focus();

    private void ClearQuery()
    {
        _settingQuery = true;
        KnowledgeSearch.Clear();
        _settingQuery = false;
    }

    private void BrowseAll(object sender, RoutedEventArgs e)
    {
        ClearQuery();
        RefreshSearch();
        FocusSearch();
    }

    private void ReturnToRequest(object sender, RoutedEventArgs e)
    {
        if (_requestSequence is null) return;
        ShowRequest();
        FocusSearch();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingQuery && KnowledgeDetail is not null) RefreshSearch();
    }

    private void SetListVisible(bool visible)
    {
        KnowledgeResults.Visibility = visible || _wide ? Visibility.Visible : Visibility.Collapsed;
        CatalogSplitter.Visibility = visible || _wide ? Visibility.Visible : Visibility.Collapsed;
        if (_wide || visible == _listVisible) return;
        if (!visible) _compactListHeight = ListRow.Height;
        ListRow.Height = visible ? _compactListHeight : new GridLength(0);
        SplitRow.Height = new GridLength(visible ? 8 : 0);
        _listVisible = visible;
    }

    private void RefreshSearch()
    {
        var matches = CommandReference.Search(KnowledgeSearch.Text);
        KnowledgeResults.ItemsSource = matches;
        SetListVisible(matches.Count != 0);
        ReturnButton.Visibility = _requestSequence is null ? Visibility.Collapsed : Visibility.Visible;
        KnowledgeStatus.Text = matches.Count == 1 ? "1 reviewed entry" : $"{matches.Count:N0} reviewed entries";
        KnowledgeResults.SelectedIndex = matches.Count == 0 ? -1 : 0;
        if (matches.Count == 0) RenderDetail(null, "No reviewed match. Try the command name or an evidence ID.");
    }

    private void KnowledgeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (KnowledgeDetail is not null)
            RenderDetail(KnowledgeResults.SelectedItem as CommandExplanation, "Select a reviewed entry.");
    }

    private void RenderDetail(CommandExplanation? explanation, string empty)
    {
        var document = ResearchDocument.Create(this);
        if (explanation is null)
            ResearchDocument.Paragraph(document, empty);
        else
        {
            ResearchDocument.Heading(document, explanation.Verb, 22);
            ResearchDocument.Paragraph(document, explanation.ExactRequest is null ? "Verb reference" : "Exact reviewed pattern");
            ResearchDocument.Heading(document, explanation.Meaning, 17);
            ResearchDocument.Field(document, "Arguments", explanation.Arguments);
            ResearchDocument.Field(document, "Expected shape", explanation.Reply);
            ResearchDocument.Field(document, "Limits", explanation.Limits);
            ResearchDocument.Field(document, "Evidence", explanation.Evidence + " (repository docs/PROTOCOL_EVIDENCE.md).");
            if (explanation.ExactRequest is { } exact)
                ResearchDocument.Field(document, "Reviewed exact request", exact, technical: true);
        }
        KnowledgeDetail.Document = document;
    }
}
