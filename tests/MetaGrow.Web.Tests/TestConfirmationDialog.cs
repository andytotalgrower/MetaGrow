using MetaGrow.Web.Components.Shared;

namespace MetaGrow.Web.Tests;

// Supply the user's popup choice to component workflow tests without opening a browser.
internal sealed class TestConfirmationDialog : ConfirmDialog
{
    public bool Answer { get; set; }
    public int Calls { get; private set; }

    public override Task<bool> ShowAsync(string message, string title, string confirmText, bool danger)
    {
        Calls++;
        return Task.FromResult(Answer);
    }
}
