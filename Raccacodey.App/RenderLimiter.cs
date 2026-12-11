namespace Raccacodey.App;

/// <summary>Keeps a component from rendering every time something changes, for what can change thousands of
/// times a second.</summary>
/// <param name="invoke">The component's <c>InvokeAsync</c>.</param>
/// <param name="render">Reads what has changed and renders it.</param>
internal sealed class RenderLimiter(Func<Action, Task> invoke, Action render)
{
    // Quick enough for a page that is only looked at.
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    private int _isPlanned;

    /// <summary>Renders soon. Can be called on any thread, and doesn't wait for it.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _isPlanned, 1) == 0) _ = RenderSoonAsync();
    }

    private async Task RenderSoonAsync()
    {
        await Task.Delay(Interval).ConfigureAwait(false);
        await invoke(() =>
        {
            // Before reading anything, so that a later change isn't missed. And only here, so that
            // renders can't pile up when they are slow.
            Volatile.Write(ref _isPlanned, 0);
            render();
        });
    }
}
