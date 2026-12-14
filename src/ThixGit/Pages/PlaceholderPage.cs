using Avalonia.Controls;
using ThixGit.Controls;

namespace ThixGit.Pages;

/// <summary>
/// A page that is not built yet (Repositories, Profile, Konten in the scaffolding): the title of the page layout, what it will do and an InfoBar
/// "Kommt gleich". One code base for all of them; several instances work side by side.
/// </summary>
public sealed class PlaceholderPage : UserControl, IThixGitPage
{
    private readonly InfoBar _message = new();

    public PlaceholderPage(string title, string intro)
    {
        PageTitle = title;
        var actions = new ActionBar();
        Content = PageLayout.List(title, intro, toolbar: null, _message, new Panel(), actions);
        _message.Show("Kommt gleich: diese Seite ist in Arbeit.", InfoSeverity.Info);
    }

    /// <summary>The title shown at the top (tests, snapshots).</summary>
    public string PageTitle { get; }

    /// <summary>The message of the page (tests).</summary>
    public string? Message => _message.Text;

    public void Refresh()
    {
    }
}
