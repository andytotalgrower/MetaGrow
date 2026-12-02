using MetaGrow.Web.Services;

namespace MetaGrow.Web.Tests;

public sealed class AppLoadingStateTests
{
    [Fact]
    public void Overlapping_requests_show_the_latest_card_and_restore_the_previous_request_when_it_finishes()
    {
        var state = new AppLoadingState(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var changes = 0; state.Changed += () => changes++;
        state.SetVisible(first, true); state.SetVisible(second, true);
        Assert.Equal(second, state.CurrentId);
        state.SetVisible(first, true); Assert.Equal(second, state.CurrentId); Assert.Equal(2, changes);
        state.SetVisible(second, false); Assert.Equal(first, state.CurrentId);
        state.SetVisible(first, false); Assert.Null(state.CurrentId); Assert.Equal(4, changes);
        state.SetVisible(first, false); Assert.Equal(4, changes);
    }

    [Fact]
    public void Completing_an_older_operation_does_not_hide_the_newer_card_or_affect_another_circuit()
    {
        var state = new AppLoadingState(); var otherCircuit = new AppLoadingState();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        state.SetVisible(first, true); state.SetVisible(second, true); state.SetVisible(first, false);
        Assert.Equal(second, state.CurrentId); Assert.Null(otherCircuit.CurrentId);
        state.SetVisible(second, false); Assert.Null(state.CurrentId);
    }
}
