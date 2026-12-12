using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.JSInterop;
using Beesharp.Client.Runs;

namespace Beesharp.Client.Chart;

/// <summary>A brushed time frame in run seconds. <see cref="ToEnd"/> is true when the brush reached the newest bar (the live edge).</summary>
public readonly record struct BrushRange(double From, double To, bool ToEnd);

/// <summary>Canvas Dock. Send only newly completed bees and the current in-flight snapshot.</summary>
public sealed class DockZoom : ComponentBase, IAsyncDisposable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public string Tag { get; set; } = "div";
    /// <summary>True when bars can be picked (popup chart); false for the passive card chart, where a click opens the card.</summary>
    [Parameter] public bool Select { get; set; }
    /// <summary>False on the cards: no magnification there (brain 0023), only the clock-driven growth of running bars.</summary>
    [Parameter] public bool Magnify { get; set; } = true;
    /// <summary>Called once with the key of the picked bar (<c>data-key</c>: bee, running bee or time bucket), not its index (brain 0026).</summary>
    [Parameter] public EventCallback<string> OnPick { get; set; }
    /// <summary>True while the user is aiming at the chart (pointer over it, finger down, keyboard focus), so the owner can hold back new bars (brain 0026).</summary>
    [Parameter] public EventCallback<bool> OnAim { get; set; }
    /// <summary>The user brushed a time frame (drag across the chart, brain 0023 update 3).</summary>
    [Parameter] public EventCallback<BrushRange> OnBrush { get; set; }
    /// <summary>The user pinched the time range with two fingers (brain 0031). The range is not clamped to the run; the owner does that.</summary>
    [Parameter] public EventCallback<BrushRange> OnZoom { get; set; }
    /// <summary>The chart's width in CSS pixels, on attach and whenever it changes (brain 0040: bursts unfold when their bees fit).</summary>
    [Parameter] public EventCallback<double> OnSize { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }
    [Parameter(CaptureUnmatchedValues = true)] public Dictionary<string, object>? Attributes { get; set; }

    [Parameter] public IReadOnlyList<BeeRecord> Bees { get; set; } = [];
    [Parameter] public int Count { get; set; }
    [Parameter] public IReadOnlyList<RunningBee> Running { get; set; } = [];
    [Parameter] public BeeShow Filter { get; set; }
    [Parameter] public double Elapsed { get; set; }
    [Parameter] public double From { get; set; }
    [Parameter] public double To { get; set; }
    [Parameter] public double BurstInterval { get; set; }
    [Parameter] public double Strength { get; set; }
    [Parameter] public int Limit { get; set; }
    [Parameter] public int? Sequence { get; set; }
    [Parameter] public bool InGroup { get; set; }
    [Parameter] public EventCallback<int[]> OnGroup { get; set; }

    private IReadOnlyList<BeeRecord>? source;
    private BeeShow filter;
    private int sent;
    private ElementReference element;
    private IJSObjectReference? module;
    private DotNetObjectReference<DockZoom>? self;
    private bool attached;
    private bool disposed;

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        b.OpenElement(0, Tag);
        b.AddMultipleAttributes(1, Attributes);
        b.AddElementReferenceCapture(2, r => element = r);
        b.AddContent(3, ChildContent);
        b.CloseElement();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (disposed) return;
        if (!firstRender) { if (attached) await UpdateAsync(); return; }
        try
        {
            module = await JS.InvokeAsync<IJSObjectReference>("import", "./dock-magnify.js");
            if (disposed) return;
            self = DotNetObjectReference.Create(this);
            await module.InvokeVoidAsync("attach", element, self, new { select = Select, magnify = Magnify });
            attached = true;
            await UpdateAsync();
        }
        catch (JSDisconnectedException) { }
        catch (OperationCanceledException) { }
    }

    private async Task UpdateAsync()
    {
        var reset = !ReferenceEquals(source, Bees) || filter != Filter || Count < sent;
        var finished = new List<double>();
        for (var i = reset ? 0 : sent; i < Count; i++)
        {
            var bee = Bees[i];
            if (!BeeBars.Includes(Filter, bee)) continue;
            finished.Add(bee.Sequence);
            finished.Add(bee.StartedAt);
            finished.Add(bee.DurationMs);
            finished.Add(bee.Failed ? 2 : bee.Outcome == BeeOutcome.Slow ? 1 : 0);
        }
        var active = new List<double>();
        if (Filter == BeeShow.All)
            foreach (var bee in Running) { active.Add(bee.Sequence); active.Add(bee.StartedAt); }
        source = Bees;
        filter = Filter;
        sent = Count;
        try
        {
            await module!.InvokeVoidAsync("update", element, new
            {
                reset, finished, active, Elapsed, From, To, Sequence, InGroup, BurstInterval, Limit,
                gain = Magnify ? Strength : 0
            });
        }
        catch (JSDisconnectedException) { }
    }

    public async Task StepAsync(int direction, int status)
    {
        try { if (attached) await module!.InvokeVoidAsync("step", element, direction, status); }
        catch (JSDisconnectedException) { }
    }

    [JSInvokable] public Task Group(int[] sequences) => OnGroup.InvokeAsync(sequences);
    [JSInvokable] public Task Pick(string key) => OnPick.InvokeAsync(key);
    [JSInvokable] public Task Aim(bool aiming) => OnAim.InvokeAsync(aiming);
    [JSInvokable] public Task Zoom(double from, double to) => OnZoom.InvokeAsync(new BrushRange(from, to, false));
    [JSInvokable] public Task Size(double width) => OnSize.InvokeAsync(width);
    [JSInvokable] public Task Brush(double from, double to, bool toEnd) => OnBrush.InvokeAsync(new BrushRange(from, to, toEnd));

    /// <summary>The owner resumes by itself (badge click): the script forgets its aiming state.</summary>
    public async Task ReleaseAsync()
    {
        try { if (module is not null && attached) await module.InvokeVoidAsync("release", element); }
        catch (JSDisconnectedException) { }
        catch (InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        try { if (module is not null) { if (attached) await module.InvokeVoidAsync("detach", element); await module.DisposeAsync(); } }
        catch (JSDisconnectedException) { }
        catch (JSException) { }
        catch (InvalidOperationException) { }
        self?.Dispose();
    }
}
