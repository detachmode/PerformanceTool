namespace Beesharp.Client.Layout;

/// <summary>Connects the header to the filter owned by the visible page.</summary>
public sealed class WorkspaceFilter
{
    public PageFilter? Page { get; private set; }
    public event Action? Changed;

    internal void Set(PageFilter? page)
    {
        Page = page;
        Changed?.Invoke();
    }
}
