using System.Text.RegularExpressions;

namespace MetaGrow.Web.Tests;

public class ResponsiveLayoutTests
{
    [Fact]
    public void Routed_work_pages_share_the_dashboard_header()
    {
        var pages = Path.Combine(FindRepositoryRoot(), "src", "MetaGrow.Web", "Components", "Pages");
        foreach (var file in Directory.EnumerateFiles(pages, "*.razor", SearchOption.AllDirectories))
        {
            var markup = File.ReadAllText(file);
            // Account management is hosted by the shared account library, including its preview redirect.
            if (!Regex.IsMatch(markup, """(?m)^@page "(?!/Account/)""")) continue;
            Assert.True(markup.Contains("<WorkAreaHeader ", StringComparison.Ordinal),
                $"{Path.GetFileName(file)} needs the shared dashboard header.");
        }
    }

    [Fact]
    public void Main_layout_defines_named_page_content_container()
    {
        var repositoryRoot = FindRepositoryRoot();
        var layoutCss = File.ReadAllText(Path.Combine(
            repositoryRoot,
            "src",
            "MetaGrow.Web",
            "Components",
            "Layout",
            "MainLayout.razor.css"));

        Assert.Contains("container-name: page-content;", layoutCss);
        Assert.Contains("container-type: inline-size;", layoutCss);
    }

    [Fact]
    public void Main_layout_links_authenticated_user_to_account_management()
    {
        var repositoryRoot = FindRepositoryRoot();
        var layout = File.ReadAllText(Path.Combine(
            repositoryRoot,
            "src",
            "MetaGrow.Web",
            "Components",
            "Layout",
            "MainLayout.razor"));

        // The account shortcut is intentionally an icon. Its destination and accessible name
        // must stay on that same link, rather than relying on a visible user-name label.
        var accountLink = Regex.Match(layout,
            """<NavLink\s+href="@AddDrawerStateToUrl\("/Account/Manage"\)"(?<attributes>[^>]*)>(?<content>.*?)</NavLink>""",
            RegexOptions.Singleline);
        Assert.True(accountLink.Success, "The account-management shortcut is missing.");
        Assert.Contains("aria-label=\"My account\"", accountLink.Groups["attributes"].Value);
        Assert.Contains("title=\"My account\"", accountLink.Groups["attributes"].Value);
        Assert.Contains("icon icon-user", accountLink.Groups["content"].Value);
        Assert.Contains("aria-hidden=\"true\"", accountLink.Groups["content"].Value);
    }

    [Fact]
    public void Main_layout_keeps_navigation_interactive_on_static_account_pages()
    {
        var repositoryRoot = FindRepositoryRoot();
        var layout = File.ReadAllText(Path.Combine(
            repositoryRoot,
            "src",
            "MetaGrow.Web",
            "Components",
            "Layout",
            "MainLayout.razor"));

        Assert.Contains("<NavMenu @rendermode=\"InteractiveServer\" />", layout);
        Assert.Contains("!HttpContext.AcceptsInteractiveRouting()", layout);
    }

    [Fact]
    public void Home_queue_uses_uniform_accessible_icon_actions()
    {
        var repositoryRoot = FindRepositoryRoot();
        var homePage = File.ReadAllText(Path.Combine(
            repositoryRoot,
            "src",
            "MetaGrow.Web",
            "Components",
            "Pages",
            "Home.razor"));

        Assert.Equal(4, homePage.Split("CssClass=\"queue-icon-button\"").Length - 1);
        Assert.Contains("aria-label=\"Edit survey\" title=\"Edit survey\"", homePage);
        Assert.Contains("aria-label=\"View online report\" title=\"View online report\"", homePage);
        Assert.Contains("aria-label=\"Print report\" title=\"Print report\"", homePage);
        Assert.Contains("aria-label=\"Delete survey\" title=\"Delete survey\"", homePage);
        Assert.Contains("IconCssClass=\"oi oi-trash\"", homePage);
    }

    [Fact]
    public void Page_width_breakpoints_use_page_content_container()
    {
        var repositoryRoot = FindRepositoryRoot();
        var pagesDirectory = Path.Combine(
            repositoryRoot,
            "src",
            "MetaGrow.Web",
            "Components",
            "Pages");
        var pageCssFiles = Directory.GetFiles(pagesDirectory, "*.razor.css", SearchOption.AllDirectories);

        Assert.NotEmpty(pageCssFiles);

        var viewportWidthBreakpoints = pageCssFiles
            .SelectMany(path => File.ReadLines(path).Select((line, index) => new { path, line, index }))
            .Where(entry => entry.line.Contains("@media", StringComparison.Ordinal)
                && entry.line.Contains("max-width", StringComparison.Ordinal))
            .Select(entry => $"{Path.GetRelativePath(repositoryRoot, entry.path)}:{entry.index + 1}")
            .ToArray();

        Assert.True(
            viewportWidthBreakpoints.Length == 0,
            $"Page layout breakpoints must query the page-content container: {string.Join(", ", viewportWidthBreakpoints)}");
        Assert.Contains(
            pageCssFiles,
            path => File.ReadAllText(path).Contains("@container page-content", StringComparison.Ordinal));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MetaGrow.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the MetaGrow repository root.");
    }
}
