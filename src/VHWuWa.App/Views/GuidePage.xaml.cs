using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using VHWuWa.App.ViewModels;

namespace VHWuWa.App.Views;

public partial class GuidePage : UserControl, IPageView
{
    private readonly GuideViewModel _vm;
    // Preserve the label AND destination of markdown links; bare HTTP(S) URLs are links too.
    private static readonly Regex Links = new(@"\[(?<label>[^\]\r\n]+)\]\((?<url>https?://[^)\s]+)\)|(?<bare>https?://[^\s<>]+)", RegexOptions.IgnoreCase);
    public GuidePage(GuideViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GuideViewModel.Selected)) GuideScroll.ScrollToTop();
        };
    }
    public void OnNavigated() => _vm.OnActivated();
    private void GuideText_Loaded(object sender, RoutedEventArgs e) => RenderLinks((TextBlock)sender);
    private void GuideText_ContextChanged(object sender, DependencyPropertyChangedEventArgs e) => RenderLinks((TextBlock)sender);
    private void RenderLinks(TextBlock text)
    {
        text.Inlines.Clear();
        if (text.DataContext is not GuideBlock block) return;
        if (block.Kind == "code") { text.Inlines.Add(new Run(block.Text)); return; }
        int at = 0;
        foreach (Match match in Links.Matches(block.Text))
        {
            text.Inlines.Add(new Run(block.Text[at..match.Index]));
            var bare = match.Groups["bare"].Success;
            var url = bare ? match.Groups["bare"].Value.TrimEnd('.', ',', ';', ')') : match.Groups["url"].Value;
            var label = bare ? url : match.Groups["label"].Value;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            {
                var link = new Hyperlink(new Run(label + " ↗")) { NavigateUri = uri, ToolTip = uri.AbsoluteUri, Cursor = Cursors.Hand };
                link.SetResourceReference(TextElement.ForegroundProperty, "Wahu.Accent");
                link.Click += (_, _) => _vm.OpenWeb(uri.AbsoluteUri);
                text.Inlines.Add(link);
                if (bare && match.Length > url.Length) text.Inlines.Add(new Run(match.Value[url.Length..]));
            }
            else text.Inlines.Add(new Run(match.Value));
            at = match.Index + match.Length;
        }
        if (at < block.Text.Length) text.Inlines.Add(new Run(block.Text[at..]));
    }
}
