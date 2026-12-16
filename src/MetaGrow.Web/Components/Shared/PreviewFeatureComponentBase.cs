using MetaGrow.Web.Services;
using Microsoft.AspNetCore.Components;

namespace MetaGrow.Web.Components.Shared;

/// <summary>Refresh only pages with previews, without reloading survey data or losing unsaved edits.</summary>
public abstract class PreviewFeatureComponentBase : ComponentBase, IDisposable
{
    [Inject] private PreviewFeatureState Previews { get; set; } = default!;
    protected bool PreviewFeaturesEnabled => Previews.Enabled;

    protected override void OnInitialized() => Previews.Changed += Refresh;
    private void Refresh() => _ = InvokeAsync(StateHasChanged);
    public void Dispose() => Previews.Changed -= Refresh;
}
