namespace MetaGrow.Web.Services;

/// <summary>Shows one loading card per circuit when independent page or popup operations overlap.</summary>
public sealed class AppLoadingState
{
    private readonly List<Guid> _active = [];
    public event Action? Changed;
    public Guid? CurrentId => _active.Count == 0 ? null : _active[^1];

    public void SetVisible(Guid id, bool visible)
    {
        // Parameter rerenders must not reorder active requests or trigger an endless notification/render loop.
        if (visible)
        {
            if (_active.Contains(id)) return;
            _active.Add(id);
        }
        else if (!_active.Remove(id)) return;
        Changed?.Invoke();
    }
}
