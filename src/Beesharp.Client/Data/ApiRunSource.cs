using System.Net.Http.Json;
using System.Text.Json;
using Beesharp.Services;
using Beesharp.Services.Runtime;
using Beesharp.Services.Scenarios;
using Beesharp.Client.Logs;
using Beesharp.Client.Runs;

namespace Beesharp.Client.Data;

/// <summary>
/// Scalable live data source talking to the ASP.NET Core server's REST API (<c>/api/runs/*</c>) backed by the run storage (DuckDB)
/// (brain 0015, 0040, 0045). Uses lightweight incremental polling (<c>afterSeq</c>) for compact bee records,
/// and lazy-loads bee calls/logs and paged/filtered log queries on demand.
/// </summary>
public sealed class ApiRunSource : IRunSource
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http;
    private readonly ScenarioCatalog catalog;
    private readonly ApiEnvironmentSource environments;
    private CancellationTokenSource? pollCts;
    private bool polling;
    private string savedFingerprint = "";
    private HashSet<string> savedEntries = [];
    private readonly Dictionary<string, LoadPlan> presets = new(StringComparer.OrdinalIgnoreCase);

    // The server owns the Live plan and the presets (brain 0047/0050). We keep a working copy that the editor mutates in place,
    // push it when it stopped changing, and pick up the server's version when it changed and we have no unpushed edits.
    private CancellationTokenSource? syncCts;
    private long serverVersion;
    private string syncedFingerprint = "";

    private string activeRunId = "";
    private string? activeRunTitle;
    private string? pendingRunTitle;
    private string? dismissedRunId;
    private DateTimeOffset activeStartedUtc = DateTimeOffset.UtcNow;
    private RunStore activeStore = new(0);
    private int lastSequence = -1;
    /// <summary>How many bees of the run the client has received, in the server's finishing order (bees finish out of sequence order, so the sequence is no cursor).</summary>
    private int receivedBees;

    private string StatusUrl() => $"api/runs/current?afterSeq={lastSequence}&afterIndex={receivedBees}" + (activeRunId is null ? "" : "&runId=" + Uri.EscapeDataString(activeRunId));
    private readonly HashSet<int> loadedDetails = [];
    private readonly HashSet<int> loadingDetails = [];
    private readonly Dictionary<string, RemoteRunSummary> runSummaryCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(string RunId, int Entry, int Limit), RemoteBeePage> runBeesCache = [];

    public LoadPlan Plan { get; private set; } = new() { DurationSeconds = 30, MaxConcurrency = 0, TimeoutSeconds = 15 };
    public string PresetName { get; private set; } = "Live plan";
    /// <summary>True while the working copy differs from what the server has (an edit is waiting to be pushed).</summary>
    public bool HasUnpushedEdits => syncedFingerprint.Length > 0 && Fingerprint(Plan) != syncedFingerprint;
    /// <summary>True once the initial plan workspace state has been fetched from the server.</summary>
    public bool HasLoadedPlan => serverVersion > 0;
    public IReadOnlyList<string> PresetNames => presets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
    public LoadPlan? GetPresetPlan(string name) => presets.TryGetValue(name, out var p) ? p : null;
    public bool HasUnsavedChanges => Fingerprint(Plan) != savedFingerprint;

    public string CurrentRunId => activeRunId;
    public DateTimeOffset CurrentStartedUtc => activeStartedUtc;
    public DateTimeOffset? ActiveStartedUtc => string.IsNullOrEmpty(activeRunId) ? null : activeStartedUtc;
    public bool IsViewingHistory { get; private set; }
    /// <summary>True while a live run is active on the server, even when this client is inspecting a stored historical run.</summary>
    public bool HasActiveRun { get; private set; }
    public string? LiveRunId { get; private set; }
    public IReadOnlyList<LiveScenarioViewDto> LiveScenarios { get; private set; } = [];
    public int LiveDuration { get; private set; }
    public double LiveElapsed { get; private set; }
    public bool LivePaused { get; private set; }
    public bool LiveShutdownRunning { get; private set; }
    public string? LiveTitle { get; private set; }
    /// <summary>Display title for the currently inspected historical run (matching preset name if any, otherwise timestamped run label).</summary>
    public string? HistoryTitle { get; private set; }
    public bool IsServerReachable { get; private set; } = true;
    public long TotalServerLogs { get; private set; }

    private void SetReachable(bool ok)
    {
        if (IsServerReachable == ok) return;
        IsServerReachable = ok;
        Changed?.Invoke();
    }
    public string StorageProvider { get; private set; } = "DuckDb";
    public string? PreflightState { get; private set; }
    public string? PreflightScriptName { get; private set; }
    public IReadOnlyList<string> PreflightLogs { get; private set; } = [];
    public string? PreflightError { get; private set; }
    public bool PreflightDismissed { get; private set; }

    public void DismissPreflight()
    {
        PreflightDismissed = true;
        Changed?.Invoke();
    }

    // Runtime data (brain 0052): fetched from /api/runs/{id}/runtime whenever the status says the version changed.
    private RuntimeDataSnapshot? runtime;
    private long runtimeVersion = -1;
    private string? runtimeFetchingRunId;

    private static bool IsActiveState(string state) => state is "Running" or "Paused" or "Preflight" or "Shutdown";

    public RunSnapshot Current { get; private set; }
    public bool IsRunning => Current.Running;
    public event Action? Changed;

    public ApiRunSource(HttpClient http, ScenarioCatalog catalog, ApiEnvironmentSource environments)
    {
        this.http = http;
        this.catalog = catalog;
        this.environments = environments;
        savedFingerprint = Fingerprint(Plan);
        savedEntries = Plan.Scenarios.Select(EntryFingerprint).ToHashSet();
        Current = EmptySnapshot(Plan);
    }

    public bool IsEntryChanged(ScenarioRunConfig entry) => !savedEntries.Contains(EntryFingerprint(entry));

    public void AddEntry(IScenario scenario)
    {
        var config = ScenarioRunConfig.CreateFor(scenario);
        var same = Plan.Scenarios.Count(s => s.ScenarioId == scenario.Id);
        config.Label = same == 0 ? scenario.Name : $"{scenario.Name} #{same + 1}";
        config.RatePerMinute = 30;
        Plan.Scenarios.Add(config);
        MarkPlanEdited();
    }

    public void DuplicateEntry(int index)
    {
        if (index < 0 || index >= Plan.Scenarios.Count) return;
        var copy = Plan.Scenarios[index].Clone();
        copy.Label = string.IsNullOrWhiteSpace(copy.Label) ? $"{copy.ScenarioId} (copy)" : $"{copy.Label} (copy)";
        Plan.Scenarios.Insert(index + 1, copy);
        MarkPlanEdited();
    }

    public void RemoveEntry(int index)
    {
        if (index < 0 || index >= Plan.Scenarios.Count) return;
        Plan.Scenarios.RemoveAt(index);
        MarkPlanEdited();
    }

    public void ClearEntries()
    {
        if (Plan.Scenarios.Count == 0 && string.Equals(PresetName, "New Plan", StringComparison.Ordinal)) return;
        Plan.Scenarios.Clear();
        MarkPlanEdited();
    }

    public void RestoreEntries(IReadOnlyList<ScenarioRunConfig> entries)
    {
        Plan.Scenarios = entries.Select(e => e.Clone()).ToList();
        MarkPlanEdited();
    }

    public void EditPlan()
    {
        if (IsRunning || IsViewingHistory || Current.IsIdlePlan) return;
        if (!string.IsNullOrEmpty(activeRunId)) dismissedRunId = activeRunId;
        ResetToIdlePlanSnapshot(unloadHistory: false);
        Changed?.Invoke();
    }

    public void MarkPlanEdited()
    {
        PresetName = "New Plan";
        if (!IsRunning)
        {
            if (!string.IsNullOrEmpty(activeRunId)) dismissedRunId = activeRunId;
            ResetToIdlePlanSnapshot(IsViewingHistory);
        }
        Changed?.Invoke();
    }

    public void SavePreset(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        PresetName = name;
        presets[name] = Plan.Clone();
        savedFingerprint = Fingerprint(Plan);
        savedEntries = Plan.Scenarios.Select(EntryFingerprint).ToHashSet();
        Changed?.Invoke();
        _ = SavePresetRemoteAsync(name, Plan.Clone());
    }

    public void LoadPreset(string name)
    {
        if (presets.TryGetValue(name, out var cached))
        {
            // Instant: show the cached copy; the server's answer (normalised to today's scenario shape) replaces it.
            PresetName = presets.Keys.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            Plan = cached.Clone();
            syncedFingerprint = Fingerprint(Plan);
            savedFingerprint = Fingerprint(Plan);
            savedEntries = Plan.Scenarios.Select(EntryFingerprint).ToHashSet();
            if (!IsRunning)
            {
                if (!string.IsNullOrEmpty(activeRunId)) dismissedRunId = activeRunId;
                ResetToIdlePlanSnapshot(IsViewingHistory);
            }
            Changed?.Invoke();
        }
        _ = LoadPresetRemoteAsync(name);
    }

    private async Task SavePresetRemoteAsync(string name, LoadPlan plan)
    {
        try
        {
            var resp = await http.PutAsJsonAsync($"api/presets/{Uri.EscapeDataString(name)}", plan, JsonOpts);
            if (resp.IsSuccessStatusCode && await resp.Content.ReadFromJsonAsync<PlanWorkspaceState>(JsonOpts) is { } state)
                AdoptState(state, replacePlan: false, syncedWith: plan);
            await LoadPresetsAsync();
        }
        catch { }
    }

    private async Task LoadPresetRemoteAsync(string name)
    {
        try
        {
            var resp = await http.PostAsync($"api/presets/{Uri.EscapeDataString(name)}/load", null);
            if (resp.IsSuccessStatusCode && await resp.Content.ReadFromJsonAsync<PlanWorkspaceState>(JsonOpts) is { } state)
                AdoptState(state, replacePlan: true, refreshOverview: true);
        }
        catch { }
    }

    private async Task LoadPresetsAsync()
    {
        try
        {
            var list = await http.GetFromJsonAsync<List<Preset>>("api/presets", JsonOpts) ?? [];
            presets.Clear();
            foreach (var p in list) presets[p.Name] = p.Plan;
            Changed?.Invoke();
        }
        catch { }
    }

    // ---------- plan sync with the server ----------

    /// <summary>Starts loading and syncing the plan and presets with the server (Live mode). Safe to call again.</summary>
    public void StartSync()
    {
        if (syncCts is not null) return;
        syncCts = new CancellationTokenSource();
        var ct = syncCts.Token;
        _ = Task.Run(() => SyncLoopAsync(ct), CancellationToken.None);
    }

    public void StopSync()
    {
        syncCts?.Cancel();
        syncCts?.Dispose();
        syncCts = null;
    }

    private async Task SyncLoopAsync(CancellationToken ct)
    {
        string? pending = null;
        var tick = 0;
        try
        {
            // First load: the server's plan replaces the empty working copy, unless the user already started editing.
            while (!ct.IsCancellationRequested && serverVersion == 0)
            {
                try
                {
                    var state = await http.GetFromJsonAsync<PlanWorkspaceState>("api/plan", JsonOpts, ct);
                    SetReachable(true);
                    if (state is not null)
                    {
                        if (Plan.Scenarios.Count == 0 || Fingerprint(Plan) == savedFingerprint) AdoptState(state, replacePlan: true);
                        else { serverVersion = state.Version; syncedFingerprint = Fingerprint(state.Plan); ApplyMeta(state); }
                        await LoadPresetsAsync();
                    }
                }
                catch (OperationCanceledException) { return; }
                catch { SetReachable(false); await Task.Delay(1500, ct); }
            }

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(400, ct);
                tick++;
                try
                {
                    var fingerprint = Fingerprint(Plan);
                    if (fingerprint != syncedFingerprint)
                    {
                        // An edit: push it once it stopped changing (the editor changes it key by key).
                        if (fingerprint == pending) { await PushPlanAsync(ct); pending = null; }
                        else pending = fingerprint;
                    }
                    else if (tick % 3 == 0)
                    {
                        pending = null;
                        await PullPlanAsync(ct);
                    }

                    if (tick % 3 == 0 && !polling)
                        await CheckRemoteRunAsync(ct);
                }
                catch (OperationCanceledException) { return; }
                catch { SetReachable(false); /* offline or restarting: try again on the next tick */ }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Asks the server for plan changes right now (after the assistant changed something) instead of waiting for the next tick.</summary>
    public async Task SyncPlanNowAsync()
    {
        try { await PullPlanAsync(CancellationToken.None); }
        catch { }
    }

    private async Task PushPlanAsync(CancellationToken ct)
    {
        var sent = Plan.Clone();
        var resp = await http.PutAsJsonAsync("api/plan", sent, JsonOpts, ct);
        SetReachable(true);
        if (!resp.IsSuccessStatusCode) return;
        var state = await resp.Content.ReadFromJsonAsync<PlanWorkspaceState>(JsonOpts, ct);
        if (state is null) return;
        serverVersion = state.Version;
        syncedFingerprint = Fingerprint(sent);
        ApplyMeta(state);
    }

    private async Task PullPlanAsync(CancellationToken ct)
    {
        var resp = await http.GetAsync($"api/plan?knownVersion={serverVersion}", ct);
        SetReachable(true);
        if (resp.StatusCode == System.Net.HttpStatusCode.NoContent || !resp.IsSuccessStatusCode) return;
        var state = await resp.Content.ReadFromJsonAsync<PlanWorkspaceState>(JsonOpts, ct);
        if (state is null || state.Version == serverVersion) return;
        // The user may have started editing while we waited: unpushed edits win (last writer wins, brain 0050).
        if (Fingerprint(Plan) != syncedFingerprint) return;
        AdoptState(state, replacePlan: true);
        await LoadPresetsAsync();
    }

    /// <summary>Takes the server's state as the truth. With <paramref name="replacePlan"/> false only the bookkeeping (version, preset, saved plan) is taken.</summary>
    private void AdoptState(PlanWorkspaceState state, bool replacePlan, LoadPlan? syncedWith = null, bool refreshOverview = false)
    {
        var isInitialLoad = serverVersion == 0;
        var presetChanged = !isInitialLoad && !string.Equals(PresetName, state.PresetName, StringComparison.OrdinalIgnoreCase);
        serverVersion = state.Version;
        PresetName = state.PresetName;
        if (replacePlan)
        {
            Plan = state.Plan.Clone();
            syncedFingerprint = Fingerprint(Plan);
            if (!IsRunning && (refreshOverview || (!IsViewingHistory && (presetChanged || string.IsNullOrEmpty(activeRunId)))))
                ResetToIdlePlanSnapshot(IsViewingHistory);
        }
        else if (syncedWith is not null) syncedFingerprint = Fingerprint(syncedWith);
        ApplyMeta(state);
    }

    private void ResetToIdlePlanSnapshot(bool unloadHistory)
    {
        IsViewingHistory = false;
        HistoryTitle = null;
        activeRunId = "";
        activeStore = new RunStore(Plan.Scenarios.Count);
        lastSequence = -1;
        receivedBees = 0;
        seenSequences.Clear();
        loadedDetails.Clear();
        loadingDetails.Clear();
        detailMissedAt.Clear();
        PreflightState = null;
        PreflightScriptName = null;
        PreflightLogs = [];
        PreflightError = null;
        PreflightDismissed = false;
        runtime = null;
        runtimeVersion = -1;
        Current = EmptySnapshot(Plan);
        if (unloadHistory) _ = UnloadHistoryAsync();
    }

    private async Task UnloadHistoryAsync()
    {
        try { await http.PostAsync("api/runs/unload", null); } catch { }
    }

    private void ApplyMeta(PlanWorkspaceState state)
    {
        PresetName = state.PresetName;
        savedFingerprint = Fingerprint(state.SavedPlan);
        savedEntries = state.SavedPlan.Scenarios.Select(EntryFingerprint).ToHashSet();
        if (Current.IsIdlePlan)
        {
            var nextTitle = string.IsNullOrWhiteSpace(PresetName) ? "New Plan" : PresetName;
            if (!string.Equals(Current.Title, nextTitle, StringComparison.Ordinal))
                Current = Current with { Title = nextTitle };
        }
        if (!string.IsNullOrWhiteSpace(state.DefaultEnvironment))
            environments.ApplyDefault(state.DefaultEnvironment);
        Changed?.Invoke();
    }

    public async Task RefreshAsync()
    {
        try
        {
            var dto = await http.GetFromJsonAsync<LiveRunStatusDto>(StatusUrl(), JsonOpts);
            SetReachable(true);
            if (dto is not null && dto.Plan.Scenarios.Count > 0)
            {
                ApplyStatus(dto);
                if (IsActiveState(dto.State)) StartPolling();
            }
        }
        catch { SetReachable(false); }
    }

    public async Task<List<LiveLogEntryDto>> FetchLiveLogsAsync(long afterId = 0, int limit = 500, CancellationToken ct = default, int? sequence = null, int? entry = null)
    {
        var url = $"api/runs/live-logs?afterId={afterId}&limit={limit}";
        if (sequence is { } seq) url += $"&sequence={seq}";
        if (entry is { } ent) url += $"&entry={ent}";
        try { return await http.GetFromJsonAsync<List<LiveLogEntryDto>>(url, JsonOpts, ct) ?? []; }
        catch { return []; }
    }

    public async Task<List<StoredRunSummary>> ListRunsAsync(int limit = 30, CancellationToken ct = default)
    {
        try { return await http.GetFromJsonAsync<List<StoredRunSummary>>($"api/runs?limit={limit}", JsonOpts, ct) ?? []; }
        catch { return []; }
    }

    /// <summary>Fetches per-entry summary metadata for a live or stored run (<c>GET /api/runs/{runId}/summary</c>), caching non-active runs in memory.</summary>
    public async Task<RemoteRunSummary?> GetRunSummaryAsync(string runId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(runId)) return null;
        if (runSummaryCache.TryGetValue(runId, out var cached)) return cached;
        try
        {
            var summary = await http.GetFromJsonAsync<RemoteRunSummary>($"api/runs/{Uri.EscapeDataString(runId)}/summary", JsonOpts, ct);
            if (summary is not null && !IsActiveState(summary.State))
                runSummaryCache[runId] = summary;
            return summary;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Fetches compact bee records for one scenario entry of a run (<c>GET /api/runs/{runId}/bees</c>), caching completed runs in memory.</summary>
    public async Task<RemoteBeePage?> GetRunBeesAsync(string runId, int entry, int limit = 5000, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(runId)) return null;
        var clampedLimit = Math.Clamp(limit, 1, 5000);
        var key = (runId, entry, clampedLimit);
        if (runBeesCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var page = await http.GetFromJsonAsync<RemoteBeePage>($"api/runs/{Uri.EscapeDataString(runId)}/bees?entry={entry}&limit={clampedLimit}", JsonOpts, ct);
            if (page is not null && (!string.Equals(runId, activeRunId, StringComparison.Ordinal) || !IsRunning))
                runBeesCache[key] = page;
            return page;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public async Task<(StoredRunSummary? Summary, string? Error)> ImportRunAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            using var streamContent = new StreamContent(content);
            form.Add(streamContent, "file", fileName);
            var resp = await http.PostAsync("api/runs/import", form, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await ReadErrorAsync(resp, ct);
                return (null, err ?? $"Import failed (HTTP {(int)resp.StatusCode}).");
            }
            var summary = await resp.Content.ReadFromJsonAsync<StoredRunSummary>(JsonOpts, ct);
            if (summary is null) return (null, "Import succeeded but returned no run summary.");
            await LoadStoredRunAsync(summary.RunId, ct);
            return (summary, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.TryGetProperty("error", out var el) ? el.GetString() : null;
        }
        catch { return null; }
    }

    // A shared URL must never invoke the legacy server-wide load operation.
    public async Task OpenLinkedRunAsync(string id, CancellationToken ct)
    {
        if (CurrentRunId == id && (IsViewingHistory || IsRunning)) return;
        if (CurrentRunId.Length == 0 && !IsViewingHistory) await RefreshAsync();
        if (!ct.IsCancellationRequested && !(CurrentRunId == id && IsRunning))
            await ReadSnapshotAsync(id, ct, allowLegacyLoad: false);
    }

    public Task LoadStoredRunAsync(string targetRunId, CancellationToken ct = default) =>
        ReadSnapshotAsync(targetRunId, ct, allowLegacyLoad: true);

    private async Task ReadSnapshotAsync(string targetRunId, CancellationToken ct, bool allowLegacyLoad)
    {
        try
        {
            var encoded = Uri.EscapeDataString(targetRunId);
            var resp = await http.GetAsync($"api/runs/{encoded}/snapshot", ct);
            if (allowLegacyLoad && !resp.IsSuccessStatusCode && resp.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
                resp = await http.PostAsync($"api/runs/{encoded}/load", null, ct);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<LiveRunStatusDto>(JsonOpts, ct);
                if (!ct.IsCancellationRequested && dto is not null && dto.RunId == targetRunId)
                {
                    StopPolling();
                    IsViewingHistory = true;
                    HistoryTitle = ResolveHistoryTitle(dto);
                    ApplySnapshot(dto);
                }
            }
        }
        catch { }
    }

    private string ResolveHistoryTitle(LiveRunStatusDto dto)
    {
        var fp = Fingerprint(dto.Plan);
        foreach (var kv in presets)
        {
            if (Fingerprint(kv.Value) == fp)
                return kv.Key;
        }
        return dto.StartedUtc != default
            ? $"Run · {dto.StartedUtc.ToLocalTime():dd MMM, HH:mm:ss}"
            : "Stored run";
    }

    /// <summary>Exits history inspection mode back to the live plan view so a new run can be configured and started.</summary>
    public void ReturnToLive()
    {
        if (!IsViewingHistory) return;
        IsViewingHistory = false;
        HistoryTitle = null;
        activeRunId = "";
        activeStore = new RunStore(Plan.Scenarios.Count);
        lastSequence = -1;
        receivedBees = 0;
        seenSequences.Clear();
        loadedDetails.Clear();
        loadingDetails.Clear();
        detailMissedAt.Clear();
        PreflightState = null;
        PreflightScriptName = null;
        PreflightLogs = [];
        PreflightError = null;
        PreflightDismissed = false;
        runtime = null;
        runtimeVersion = -1;
        Current = EmptySnapshot(Plan);
        Changed?.Invoke();
        _ = UnloadAndResumeAsync();
    }

    private async Task UnloadAndResumeAsync()
    {
        try
        {
            if (!HasActiveRun)
                await http.PostAsync("api/runs/unload", null);
            var dto = await http.GetFromJsonAsync<LiveRunStatusDto>(StatusUrl(), JsonOpts);
            if (dto is not null && !IsViewingHistory)
            {
                UpdateLiveShadow(dto);
                if (IsActiveState(dto.State))
                {
                    dismissedRunId = null;
                    ApplyStatus(dto);
                    StartPolling();
                }
                else if (!string.IsNullOrEmpty(dto.RunId))
                {
                    dismissedRunId = dto.RunId;
                }
            }
        }
        catch { }
    }

    /// <summary>Lazily fetches one bee's full calls and logs from run storage on demand.</summary>
    public async Task EnsureBeeDetailLoadedAsync(int sequence, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(activeRunId) || loadedDetails.Contains(sequence)) return;
        // A bee whose detail is not there yet (the server writes it a moment after the bee finished) is asked again after a few seconds, not on every refresh.
        if (detailMissedAt.TryGetValue(sequence, out var missedAt) && Environment.TickCount64 - missedAt < 3000) return;
        if (!loadingDetails.Add(sequence)) return;
        var store = activeStore;
        try
        {
            var detail = await http.GetFromJsonAsync<StoredBeeDetail>(
                $"api/runs/{Uri.EscapeDataString(activeRunId)}/bees/{sequence}", JsonOpts, ct);
            if (store != activeStore) return;
            if (detail is null) { detailMissedAt[sequence] = Environment.TickCount64; return; }
            detailMissedAt.Remove(sequence);
            var beeDetail = RemoteBeeDetail.Build(detail, activeStore, activeStartedUtc, detail.Entry);
            activeStore.ReplaceDetail(beeDetail);
            loadedDetails.Add(sequence);
            Changed?.Invoke();
        }
        catch { if (store == activeStore) detailMissedAt[sequence] = Environment.TickCount64; }
        finally { if (store == activeStore) loadingDetails.Remove(sequence); }
    }

    /// <summary>Queries the server's indexed, filtered, paged logs of the loaded run (a live run or one from the history).</summary>
    public async Task<LogPageResult?> QueryLogsAsync(LogFilter filter, int offset, int limit, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(activeRunId) || filter.Contradicts) return new LogPageResult(0, offset, limit, []);
        var url = $"api/runs/{Uri.EscapeDataString(activeRunId)}/logs?offset={offset}&limit={limit}{LogFilterParts(filter)}";
        return await http.GetFromJsonAsync<LogPageResult>(url, JsonOpts, ct);
    }

    /// <summary>The counts behind the Logs page's filter column for the loaded run (brain 0059).</summary>
    public async Task<LogFacets?> QueryLogFacetsAsync(LogFilter filter, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(activeRunId)) return new LogFacets(0, new Dictionary<string, long>(), [], []);
        if (filter.Contradicts) return new LogFacets(0, new Dictionary<string, long>(), [], []);
        var parts = LogFilterParts(filter);
        var url = $"api/runs/{Uri.EscapeDataString(activeRunId)}/logs/facets{(parts.Length > 0 ? "?" + parts[1..] : "")}";
        return await http.GetFromJsonAsync<LogFacets>(url, JsonOpts, ct);
    }

    // Keep only the last overview and detail for a finished run.
    // Live queries must still reach storage during the final refreshes after a stop.
    private (string Url, CallEndpointsResult Result)? storedEndpoints;
    private (string Url, CallEndpointDetailDto Result)? storedDetail;
    private bool CanReuseCalls => Current.State == FakeRunState.Finished;

    internal void ClearCallResults()
    {
        storedEndpoints = null;
        storedDetail = null;
    }

    public async Task<CallEndpointsResult?> QueryCallEndpointsAsync(int? entry, bool slowOnly, bool failedOnly, double? minMs, string? search, CancellationToken ct = default, string? runId = null)
    {
        runId ??= activeRunId;
        if (string.IsNullOrEmpty(runId)) return new CallEndpointsResult([], 0, 0, 0);
        var parts = new List<string>();
        if (entry is { } e) parts.Add($"entry={e}");
        if (slowOnly) parts.Add("slowOnly=true");
        if (failedOnly) parts.Add("failedOnly=true");
        if (minMs is > 0) parts.Add($"minMs={minMs.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(search)) parts.Add($"search={Uri.EscapeDataString(search.Trim())}");
        var qs = parts.Count > 0 ? "?" + string.Join('&', parts) : "";
        var url = $"api/runs/{Uri.EscapeDataString(runId)}/calls/endpoints{qs}";
        ct.ThrowIfCancellationRequested();
        var reuse = CanReuseCalls;
        if (reuse && storedEndpoints is { } cached && cached.Url == url) return cached.Result;
        var result = await http.GetFromJsonAsync<CallEndpointsResult>(url, JsonOpts, ct);
        if (reuse && result is not null) storedEndpoints = (url, result);
        return result;
    }

    public Task<CallEndpointsResult?> GetCallEndpointsForRunAsync(string runId, CancellationToken ct = default) =>
        http.GetFromJsonAsync<CallEndpointsResult>($"api/runs/{Uri.EscapeDataString(runId)}/calls/endpoints", JsonOpts, ct);

    public async Task<CallEndpointDetailDto?> QueryCallEndpointDetailAsync(
        string endpoint,
        int? entry,
        string? show,
        double? minMs,
        double? maxMs,
        double? fromSec,
        double? toSec,
        string? sort,
        int offset,
        int limit,
        int maxPoints,
        CancellationToken ct = default, string? runId = null)
    {
        runId ??= activeRunId;
        if (string.IsNullOrEmpty(runId) || string.IsNullOrWhiteSpace(endpoint)) return null;
        var parts = new List<string>
        {
            $"endpoint={Uri.EscapeDataString(endpoint)}",
            $"offset={offset}",
            $"limit={limit}",
            $"maxPoints={maxPoints}",
        };
        if (entry is { } e) parts.Add($"entry={e}");
        if (!string.IsNullOrWhiteSpace(show)) parts.Add($"show={Uri.EscapeDataString(show)}");
        if (minMs is { } lo) parts.Add($"minMs={lo.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (maxMs is { } hi) parts.Add($"maxMs={hi.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (fromSec is { } fs) parts.Add($"fromSec={fs.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (toSec is { } ts) parts.Add($"toSec={ts.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(sort)) parts.Add($"sort={Uri.EscapeDataString(sort)}");
        var url = $"api/runs/{Uri.EscapeDataString(runId)}/calls/detail?{string.Join('&', parts)}";
        ct.ThrowIfCancellationRequested();
        var reuse = CanReuseCalls;
        if (reuse && storedDetail is { } cached && cached.Url == url) return cached.Result;
        var result = await http.GetFromJsonAsync<CallEndpointDetailDto>(url, JsonOpts, ct);
        if (reuse && result is not null) storedDetail = (url, result);
        return result;
    }

    /// <summary>"&amp;entry=1&amp;level..." parts of the server's log query for a filter.</summary>
    private static string LogFilterParts(LogFilter f)
    {
        var sb = new System.Text.StringBuilder();
        if (f.Entry is { } e) sb.Append("&entry=").Append(e);
        if (f.Step is { } st && f.Entry is >= 0) sb.Append("&step=").Append(st);
        if (f.EffectiveBee is { } b) sb.Append("&bee=").Append(b);
        if (f.Outcome == Beesharp.Client.Chart.BeeShow.Failed) sb.Append("&failed=true");
        if (f.Outcome == Beesharp.Client.Chart.BeeShow.Slow) sb.Append("&slow=true");
        if (f.Levels.Count > 0) sb.Append("&levels=").Append(Uri.EscapeDataString(string.Join(',', f.Levels)));
        if (f.SearchParts.Text.Length > 0) sb.Append("&search=").Append(Uri.EscapeDataString(f.SearchParts.Text));
        return sb.ToString();
    }

    public void Start()
    {
        if (HasActiveRun || Plan.Scenarios.Count == 0) return;
        pendingRunTitle = string.IsNullOrWhiteSpace(PresetName) ? "New Plan" : PresetName;
        _ = StartRemoteAsync();
    }

    // Pause only holds the run on the server (no new bees, bees in flight finish); Stop ends it (brain 0027).
    public void Pause() => _ = PostControlAsync("api/runs/pause");
    public void Resume() => _ = PostControlAsync("api/runs/resume");

    private async Task PostControlAsync(string url)
    {
        try
        {
            var resp = await http.PostAsync(url, null);
            if (resp.IsSuccessStatusCode && await resp.Content.ReadFromJsonAsync<LiveRunStatusDto>(JsonOpts) is { } dto) ApplyStatus(dto);
        }
        catch { }
    }

    public void Stop() => _ = StopRemoteAsync();

    private async Task StartRemoteAsync()
    {
        try
        {
            var resp = await http.PostAsJsonAsync("api/runs/start", new { plan = Plan, environmentName = environments.ActiveName }, JsonOpts);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<LiveRunStatusDto>(JsonOpts);
                if (dto is not null) ApplyStatus(dto);
                StartPolling();
            }
        }
        catch { }
    }

    private async Task StopRemoteAsync()
    {
        StopPolling();
        try
        {
            var resp = await http.PostAsync("api/runs/stop", null);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<LiveRunStatusDto>(JsonOpts);
                if (dto is not null)
                {
                    ApplyStatus(dto);
                    // The shutdown program still runs after a stop (brain 0052): keep watching until it is done.
                    if (IsActiveState(dto.State)) StartPolling();
                }
            }
        }
        catch { }
    }

    private void UpdateLiveShadow(LiveRunStatusDto dto)
    {
        var active = IsActiveState(dto.State);
        var paused = dto.State == "Paused";
        var shutdownRunning = dto.ShutdownState == "Running";
        var changed = HasActiveRun != active || (active && LiveRunId != dto.RunId)
            || LivePaused != paused
            || LiveShutdownRunning != shutdownRunning
            || (active && Math.Abs(LiveElapsed - dto.ElapsedSeconds) >= 0.5);
        HasActiveRun = active;
        LiveRunId = active ? dto.RunId : null;
        LiveScenarios = active ? dto.Scenarios : [];
        LiveDuration = active ? dto.Plan.DurationSeconds : 0;
        LiveElapsed = active ? dto.ElapsedSeconds : 0;
        LivePaused = paused;
        LiveShutdownRunning = shutdownRunning;
        LiveTitle = active ? ResolveHistoryTitle(dto) : null;
        if (changed && IsViewingHistory) Changed?.Invoke();
    }

    private async Task CheckRemoteRunAsync(CancellationToken ct)
    {
        var statusOnly = IsViewingHistory;
        var url = statusOnly ? "api/runs/current?afterSeq=2147483647&maxBees=1" : StatusUrl();
        var resp = await http.GetAsync(url, ct);
        SetReachable(true);
        if (!resp.IsSuccessStatusCode) return;
        var dto = await resp.Content.ReadFromJsonAsync<LiveRunStatusDto>(JsonOpts, ct);
        if (dto is null || statusOnly != IsViewingHistory || polling) return;
        UpdateLiveShadow(dto);
        if (IsViewingHistory) return;
        var runChanged = !string.IsNullOrEmpty(dto.RunId)
            && !string.Equals(dto.RunId, activeRunId, StringComparison.Ordinal)
            && !string.Equals(dto.RunId, dismissedRunId, StringComparison.Ordinal);
        if (IsActiveState(dto.State) || runChanged)
        {
            dismissedRunId = null;
            ApplySnapshot(dto);
            if (IsActiveState(dto.State)) StartPolling();
        }
    }

    private void StartPolling()
    {
        if (IsViewingHistory) return;
        StopPolling();
        var cts = new CancellationTokenSource();
        pollCts = cts;
        polling = true;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(PreflightState == "Running" ? 250 : 300, ct);
                        var dto = await http.GetFromJsonAsync<LiveRunStatusDto>(StatusUrl(), JsonOpts, ct);
                        if (ct.IsCancellationRequested) break;
                        if (dto is not null)
                        {
                            ApplyStatus(dto);
                            if (!IsActiveState(dto.State)) break;
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch { await Task.Delay(1000, ct); }
                }
            }
            finally
            {
                if (ReferenceEquals(pollCts, cts)) polling = false;
            }
        }, CancellationToken.None);
    }

    private void StopPolling()
    {
        polling = false;
        pollCts?.Cancel();
        pollCts?.Dispose();
        pollCts = null;
    }

    private readonly HashSet<int> seenSequences = [];
    private readonly Dictionary<int, long> detailMissedAt = [];

    private void ApplyStatus(LiveRunStatusDto dto)
    {
        // A refresh or control request can finish after the user opened history.
        UpdateLiveShadow(dto);
        if (!IsViewingHistory) ApplySnapshot(dto);
    }

    private void ApplySnapshot(LiveRunStatusDto dto)
    {
        var count = dto.Plan.Scenarios.Count;
        if (!string.Equals(activeRunId, dto.RunId, StringComparison.Ordinal))
        {
            ClearCallResults();
            activeRunId = dto.RunId;
            activeRunTitle = pendingRunTitle ?? ResolveHistoryTitle(dto);
            pendingRunTitle = null;
            activeStartedUtc = dto.StartedUtc;
            activeStore = new RunStore(count);
            lastSequence = -1;
            receivedBees = 0;
            seenSequences.Clear();
            loadedDetails.Clear();
            loadingDetails.Clear();
            detailMissedAt.Clear();
            PreflightDismissed = false;
            runtime = null;
            runtimeVersion = -1;
        }

        TotalServerLogs = dto.TotalLogs;
        StorageProvider = dto.StorageProvider;
        if (dto.PreflightState == "Running") PreflightDismissed = false;
        PreflightState = dto.PreflightState;
        PreflightScriptName = dto.PreflightScriptName;
        PreflightLogs = dto.PreflightLogs ?? [];
        PreflightError = dto.PreflightError;

        foreach (var a in dto.NewBees)
        {
            if (a.Entry < 0 || a.Entry >= count) continue;
            if (!seenSequences.Add(a.Sequence)) continue; // two overlapping polls can deliver the same bee twice
            var errId = activeStore.Errors.Intern(a.Error);
            var record = new BeeRecord(a.Sequence, a.Entry, a.StartedAt, a.DurationMs, a.SlowCalls, errId, activeStore.Errors, RatioCode: a.RatioCode, FailedStep: a.FailedStep, FailedRep: a.FailedRep);
            var placeholderCall = new FakeCall(0, "Loading…", 0, a.DurationMs, a.StatusCode, errId, Skipped: false, ThinkBeforeMs: 0, Slow: a.SlowCalls > 0, TypicalMs: null, Errors: activeStore.Errors, Step: Math.Max(0, a.FailedStep), Rep: Math.Max(0, a.FailedRep));
            var detail = new BeeDetail(a.Sequence, a.Entry, [placeholderCall], () => []);
            activeStore.Complete(record, detail);
            if (a.Sequence > lastSequence) lastSequence = a.Sequence;
        }
        if (dto.LastSequence > lastSequence) lastSequence = dto.LastSequence;
        if (dto.NextBeeIndex > receivedBees) receivedBees = dto.NextBeeIndex;

        var labels = dto.Plan.Scenarios.Select(s => string.IsNullOrWhiteSpace(s.Label) ? s.ScenarioId : s.Label).ToList();
        var views = new ScenarioView[count];
        for (var i = 0; i < count; i++)
        {
            var sv = i < dto.Scenarios.Count ? dto.Scenarios[i] : new LiveScenarioViewDto(0, 0, 0, 0, 0, 0, 0);
            var keptCount = activeStore.Bees(i).Count;
            views[i] = new ScenarioView(keptCount, sv.Failed, sv.SlowBees, sv.SlowCalls, sv.InFlight, sv.Starts);
        }

        var state = dto.State switch
        {
            "Running" or "Preflight" or "Shutdown" => FakeRunState.Running,
            "Paused" => FakeRunState.Paused,
            "Finished" => FakeRunState.Finished,
            _ => FakeRunState.Idle,
        };

        if (string.IsNullOrEmpty(dto.RunId) && state == FakeRunState.Idle)
        {
            Current = EmptySnapshot(Plan);
            Changed?.Invoke();
            return;
        }

        IReadOnlyList<RunningBee>[]? beesInFlight = null;
        if (dto.RunningBees is { Count: > 0 } && count > 0)
        {
            var buckets = new List<RunningBee>[count];
            for (var i = 0; i < count; i++) buckets[i] = [];
            foreach (var rb in dto.RunningBees)
            {
                if (rb.Entry >= 0 && rb.Entry < count)
                    buckets[rb.Entry].Add(new RunningBee(rb.Sequence, rb.Entry, rb.StartedAt, [], rb.Step, rb.Rep, rb.StepVisits));
            }
            beesInFlight = buckets;
        }

        IReadOnlyList<ScenarioSteps>? steps = null;
        if (count > 0)
        {
            var mapped = new ScenarioSteps[count];
            var anySteps = false;
            for (var i = 0; i < count; i++)
            {
                var raw = dto.Steps is not null && i < dto.Steps.Count ? dto.Steps[i] : catalog.Find(dto.Plan.Scenarios[i].ScenarioId)?.Steps;
                if (raw is { Count: > 0 })
                {
                    anySteps = true;
                    var hasTimes = raw.Any(st => st.Times is > 1);
                    mapped[i] = new ScenarioSteps(
                        raw.Select(st => st.Name).ToArray(),
                        hasTimes ? raw.Select(st => st.Times ?? 1).ToArray() : null);
                }
                else
                {
                    mapped[i] = ScenarioSteps.None;
                }
            }
            if (anySteps) steps = mapped;
        }

        var viewMode = IsViewingHistory
            ? RunViewMode.HistoricalRun
            : state is FakeRunState.Running or FakeRunState.Paused
                ? RunViewMode.LiveRun
                : state == FakeRunState.Finished
                    ? RunViewMode.FinishedRun
                    : RunViewMode.IdlePlan;
        var title = viewMode == RunViewMode.HistoricalRun
            ? (HistoryTitle ?? ResolveHistoryTitle(dto))
            : viewMode == RunViewMode.IdlePlan
                ? (string.IsNullOrWhiteSpace(PresetName) ? "New Plan" : PresetName)
                : (activeRunTitle ?? ResolveHistoryTitle(dto));

        Current = new RunSnapshot(
            state,
            dto.ElapsedSeconds,
            dto.Plan,
            labels,
            views,
            activeStore,
            beesInFlight,
            runtime,
            dto.ShutdownState is null ? null : new ProgramRun(dto.ShutdownState, dto.ShutdownScriptName ?? "shutdown.cs", dto.ShutdownError, dto.ShutdownLogs ?? []),
            dto.PreflightState is null ? null : new ProgramRun(dto.PreflightState, dto.PreflightScriptName ?? "preflight.cs", dto.PreflightError, dto.PreflightLogs ?? []),
            steps,
            viewMode,
            title,
            dto.StartedUtc);
        Changed?.Invoke();
        if (dto.RunId.Length > 0 && dto.RuntimeVersion != runtimeVersion && runtimeFetchingRunId != dto.RunId) _ = FetchRuntimeAsync(dto.RunId, dto.RuntimeVersion, count);
    }

    /// <summary>Loads the runtime data of a run (live values, or the final values of a past run) and puts it into <see cref="Current"/>.</summary>
    private async Task FetchRuntimeAsync(string runId, long version, int entries)
    {
        runtimeFetchingRunId = runId;
        try
        {
            var resp = await http.GetAsync($"api/runs/{Uri.EscapeDataString(runId)}/runtime");
            RuntimeDataSnapshot? loaded;
            if (resp.IsSuccessStatusCode) loaded = await resp.Content.ReadFromJsonAsync<RuntimeDataSnapshot>(JsonOpts);
            else if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) loaded = RuntimeDataSnapshot.Empty(entries); // an older run that kept none
            else return;
            if (loaded is null || !string.Equals(activeRunId, runId, StringComparison.Ordinal)) return;
            runtime = loaded;
            runtimeVersion = version;
            Current = Current with { Runtime = loaded };
            Changed?.Invoke();
        }
        catch { /* offline: the next poll tries again */ }
        finally { if (runtimeFetchingRunId == runId) runtimeFetchingRunId = null; }
    }

    private RunSnapshot EmptySnapshot(LoadPlan plan)
    {
        var count = plan.Scenarios.Count;
        var labels = plan.Scenarios.Select(s => string.IsNullOrWhiteSpace(s.Label) ? s.ScenarioId : s.Label).ToList();
        var views = Enumerable.Range(0, count).Select(_ => new ScenarioView(0, 0, 0, 0, 0, 0)).ToArray();
        IReadOnlyList<ScenarioSteps>? steps = null;
        if (count > 0)
        {
            var mapped = new ScenarioSteps[count];
            var anySteps = false;
            for (var i = 0; i < count; i++)
            {
                var raw = catalog.Find(plan.Scenarios[i].ScenarioId)?.Steps;
                if (raw is { Count: > 0 })
                {
                    anySteps = true;
                    var hasTimes = raw.Any(st => st.Times is > 1);
                    mapped[i] = new ScenarioSteps(
                        raw.Select(st => st.Name).ToArray(),
                        hasTimes ? raw.Select(st => st.Times ?? 1).ToArray() : null);
                }
                else
                {
                    mapped[i] = ScenarioSteps.None;
                }
            }
            if (anySteps) steps = mapped;
        }
        var title = string.IsNullOrWhiteSpace(PresetName) ? "New Plan" : PresetName;
        return new RunSnapshot(FakeRunState.Idle, 0, plan.Clone(), labels, views, new RunStore(count), Steps: steps, ViewMode: RunViewMode.IdlePlan, Title: title);
    }

    private static string Fingerprint(LoadPlan plan) => JsonSerializer.Serialize(plan, JsonOpts);
    private static string EntryFingerprint(ScenarioRunConfig e) => JsonSerializer.Serialize(e, JsonOpts);

    public void Dispose() { StopPolling(); StopSync(); }
}

/// <summary>Per-entry summary returned by <c>GET /api/runs/{runId}/summary</c>.</summary>
public sealed record RemoteEntrySummary(
    int Entry,
    string Label,
    int Starts,
    int Finished,
    int InFlight,
    int Failed,
    int SlowBees,
    int SlowCalls,
    int Dropped,
    double BeesPerMinute,
    string? ScenarioId = null,
    SpawningPattern? Pattern = null,
    double? RatePerMinute = null,
    int? BeesPerBurst = null,
    double? BurstsPerMinute = null);

/// <summary>Run summary returned by <c>GET /api/runs/{runId}/summary</c>.</summary>
public sealed record RemoteRunSummary(
    string RunId,
    string State,
    double ElapsedSeconds,
    DateTimeOffset StartedUtc,
    int TotalBees,
    int FailedBees,
    int SlowBees,
    long TotalLogs,
    string? Error,
    IReadOnlyList<RemoteEntrySummary> Entries);

/// <summary>Compact bee record returned by <c>GET /api/runs/{runId}/bees</c>.</summary>
public sealed record RemoteBeeSummary(
    int Sequence,
    int Entry,
    double StartedAt,
    double DurationMs,
    int? StatusCode,
    long Bytes,
    string? Error,
    int SlowCalls,
    int FailedStep = -1,
    int FailedRep = -1);

/// <summary>Paged bee listing returned by <c>GET /api/runs/{runId}/bees</c>.</summary>
public sealed record RemoteBeePage(long Total, IReadOnlyList<RemoteBeeSummary> Items);
