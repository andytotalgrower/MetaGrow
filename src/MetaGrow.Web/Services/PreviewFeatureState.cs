namespace MetaGrow.Web.Services;

/// <summary>Previews stay off until the toolbar confirms the signed-in account's preference.</summary>
public sealed class PreviewFeatureState
{
    public bool Enabled { get; private set; }
    public event Action? Changed;

    public void SetEnabled(bool enabled)
    {
        if (Enabled == enabled) return;
        Enabled = enabled;
        Changed?.Invoke();
    }
}
