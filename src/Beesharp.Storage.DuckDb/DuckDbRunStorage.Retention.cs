using Beesharp.Contracts;
using System.Text.Json;
using DuckDB.NET.Data;

namespace Beesharp.Services.Storage;

/// <summary>Internal configuration and test hooks for DuckDB retention, live shedding, and startup compaction (brain 0077).</summary>
internal sealed record DuckDbRetentionSettings(
    long? MaxSizeBytes = null,
    double TargetWatermarkRatio = 0.80,
    double ShedStage2Ratio = 1.15,
    double ShedStage3Ratio = 1.35,
    double CompactionMinFreeRatio = 0.30,
    double CompactionDiskSpaceFactor = 1.5,
    TimeSpan? PeriodicCheckInterval = null,
    int Tier3MaxFailedBees = 200,
    int Tier3MaxFailedLogLines = 5_000,
    Func<long>? LogicalSizeOverride = null,
    Func<long>? AvailableFreeSpaceOverride = null);

public sealed partial class DuckDbRunStorage
{
    private static readonly TimeSpan DefaultPeriodicRetentionInterval = TimeSpan.FromSeconds(30);

    private readonly record struct DatabaseSizeInfo(long BlockSize, long TotalBlocks, long UsedBlocks, long FreeBlocks, long WalBytes)
    {
        public long UsedBytes => UsedBlocks * BlockSize + WalBytes;
        public double FreeBlockRatio => TotalBlocks > 0 ? (double)FreeBlocks / TotalBlocks : 0.0;
    }

    private readonly record struct CandidateRun(string RunId, RunTrimmedFlags Flags, bool Pinned);

    /// <summary>Current live shedding stage for the active run (0 = off, 1 = &gt;100%, 2 = &gt;115%, 3 = &gt;135% / I/O error). Exposed for tests.</summary>
    internal int CurrentLiveShedStage
    {
        get
        {
            lock (dbLock) return liveShedStage;
        }
    }

    /// <summary>Deletes a stored run and all associated data across all tables, then garbage-collects unreferenced source blobs (brain 0077).</summary>
    /// <param name="runId">Unique identifier of the run to delete.</param>
    /// <param name="ct">Cancellation token used while flushing pending writes.</param>
    /// <returns><see langword="true"/> if the run existed and was deleted; otherwise <see langword="false"/>.</returns>
    public async Task<bool> DeleteRunAsync(string runId, CancellationToken ct = default)
    {
        await FlushAsync(ct);
        lock (dbLock)
        {
            if (!DeleteRunLocked(runId)) return false;
            CheckpointLocked();
            return true;
        }
    }

    private bool RunExistsLocked(string runId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM runs WHERE run_id = $1;";
        cmd.Parameters.Add(new DuckDBParameter(runId));
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private bool DeleteRunLocked(string runId)
    {
        if (!RunExistsLocked(runId)) return false;
        using var transaction = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DELETE FROM logs WHERE run_id = $1;
                DELETE FROM calls WHERE run_id = $1;
                DELETE FROM bees WHERE run_id = $1;
                DELETE FROM trace_spans WHERE run_id = $1;
                DELETE FROM trace_fetches WHERE run_id = $1;
                DELETE FROM run_runtime WHERE run_id = $1;
                DELETE FROM run_steps WHERE run_id = $1;
                DELETE FROM run_programs WHERE run_id = $1;
                DELETE FROM run_sources WHERE run_id = $1;
                DELETE FROM run_call_summaries WHERE run_id = $1;
                DELETE FROM runs WHERE run_id = $1;
                DELETE FROM source_blobs WHERE sha256 NOT IN (SELECT DISTINCT sha256 FROM run_sources);
                """;
            cmd.Parameters.Add(new DuckDBParameter(runId));
            cmd.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    private int GetShedStage(string runId) =>
        activeRunId is not null && string.Equals(activeRunId, runId, StringComparison.Ordinal) ? liveShedStage : 0;

    private bool ShouldPersistBeeLogs(string runId, bool isFailed, bool isSlow)
    {
        var stage = GetShedStage(runId);
        return stage switch
        {
            0 => true,
            1 => isFailed || isSlow,
            2 => isFailed,
            _ => false,
        };
    }

    private void MaybeRunPeriodicRetentionLocked()
    {
        if (retention.MaxSizeBytes is not > 0 || activeRunId is null) return;
        var intervalMs = (long)(retention.PeriodicCheckInterval ?? DefaultPeriodicRetentionInterval).TotalMilliseconds;
        var now = Environment.TickCount64;
        if (now - lastRetentionCheckTick < intervalMs) return;
        lastRetentionCheckTick = now;
        EnforceRetentionLocked();
    }

    /// <summary>Forces an immediate retention check under <see cref="dbLock"/>. Exposed for deterministic unit tests.</summary>
    internal void RunRetentionNow()
    {
        lock (dbLock) EnforceRetentionLocked();
    }

    private void EnforceRetentionLocked()
    {
        if (retention.MaxSizeBytes is not > 0) return;
        var maxBytes = retention.MaxSizeBytes.Value;
        var used = GetLogicalUsedBytesLocked();
        if (used <= maxBytes) return;

        // A large WAL can push the estimate over the cap even when the checkpointed data fits.
        if (retention.LogicalSizeOverride is null && !IsInMemoryPath(DatabasePath))
        {
            if (!CheckpointLocked()) return;
            used = GetLogicalUsedBytesLocked();
            if (used <= maxBytes) return;
        }

        var targetBytes = (long)(maxBytes * retention.TargetWatermarkRatio);
        var allRuns = LoadCandidateRunsLocked();
        var newestRunId = allRuns.Count > 0 ? allRuns[^1].RunId : null;

        // Eligible for automated cleanup: non-active, non-pinned runs ordered oldest-first.
        var candidates = allRuns
            .Where(r => !r.Pinned && !string.Equals(r.RunId, activeRunId, StringComparison.Ordinal))
            .ToList();

        // Tier 1: trim ok bee logs (oldest first)
        for (var i = 0; i < candidates.Count && used > targetBytes; i++)
        {
            var r = candidates[i];
            if ((r.Flags & RunTrimmedFlags.OkLogs) != 0) continue;
            ApplyTier1Locked(r.RunId);
            candidates[i] = r with { Flags = r.Flags | RunTrimmedFlags.OkLogs };
            if (!CheckpointLocked()) return;
            used = GetLogicalUsedBytesLocked();
        }

        // Tier 2: drop call headers and fetched distributed traces (oldest first)
        for (var i = 0; i < candidates.Count && used > targetBytes; i++)
        {
            var r = candidates[i];
            if ((r.Flags & RunTrimmedFlags.HeadersAndTraces) != 0) continue;
            ApplyTier2Locked(r.RunId);
            candidates[i] = r with { Flags = r.Flags | RunTrimmedFlags.HeadersAndTraces };
            if (!CheckpointLocked()) return;
            used = GetLogicalUsedBytesLocked();
        }

        // Tier 3: snapshot call summaries, drop calls and non-failed bee logs, cap failed bee logs (oldest first)
        for (var i = 0; i < candidates.Count && used > targetBytes; i++)
        {
            var r = candidates[i];
            if ((r.Flags & RunTrimmedFlags.SummaryOnly) != 0) continue;
            ApplyTier3Locked(r.RunId);
            candidates[i] = r with { Flags = r.Flags | RunTrimmedFlags.SummaryOnly };
            if (!CheckpointLocked()) return;
            used = GetLogicalUsedBytesLocked();
        }

        // Tier 4: delete oldest runs completely, never deleting the newest / only remaining run
        for (var i = 0; i < candidates.Count && used > targetBytes; i++)
        {
            var r = candidates[i];
            if (string.Equals(r.RunId, newestRunId, StringComparison.Ordinal)) continue;
            if (!DeleteRunLocked(r.RunId) || !CheckpointLocked()) return;
            used = GetLogicalUsedBytesLocked();
        }

        if (used <= maxBytes) return;

        if (activeRunId is not null)
        {
            var ratio = (double)used / maxBytes;
            var stage = ratio >= retention.ShedStage3Ratio ? 3
                : ratio >= retention.ShedStage2Ratio ? 2
                : 1;
            EngageLiveSheddingLocked(stage, used, maxBytes);
        }
        else
        {
            logger?.LogWarning(
                "DuckDB storage logical size ({UsedMb:F1} MB) still exceeds Storage:MaxSizeMb ({MaxMb:F1} MB) after Tiers 1-3; keeping the newest/only run.",
                used / (1024.0 * 1024.0), maxBytes / (1024.0 * 1024.0));
        }
    }

    private List<CandidateRun> LoadCandidateRunsLocked()
    {
        var list = new List<CandidateRun>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT run_id, COALESCE(trimmed_flags, 0), COALESCE(pinned, FALSE)
            FROM runs
            ORDER BY started_utc ASC, run_id ASC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new CandidateRun(
                r.GetString(0),
                (RunTrimmedFlags)Convert.ToInt32(r.GetValue(1)),
                r.GetBoolean(2)));
        }
        return list;
    }

    private void ApplyTier1Locked(string runId)
    {
        using var transaction = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            DELETE FROM logs WHERE run_id = $1 AND is_failed = FALSE AND is_slow = FALSE AND entry >= 0;
            UPDATE runs SET trimmed_flags = COALESCE(trimmed_flags, 0) | {(int)RunTrimmedFlags.OkLogs} WHERE run_id = $1;
            """;
        cmd.Parameters.Add(new DuckDBParameter(runId));
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    private void ApplyTier2Locked(string runId)
    {
        using var transaction = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            UPDATE calls SET headers_json = NULL WHERE run_id = $1;
            DELETE FROM trace_spans WHERE run_id = $1;
            DELETE FROM trace_fetches WHERE run_id = $1;
            UPDATE runs SET trimmed_flags = COALESCE(trimmed_flags, 0) | {(int)RunTrimmedFlags.HeadersAndTraces} WHERE run_id = $1;
            """;
        cmd.Parameters.Add(new DuckDBParameter(runId));
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    private void ApplyTier3Locked(string runId)
    {
        using var transaction = conn.BeginTransaction();
        // Snapshot per-endpoint aggregates before deleting raw calls
        var facts = LoadCallFacts(runId);
        if (facts.Count > 0)
        {
            var summary = CallAnalytics.BuildEndpoints(facts);
            var json = JsonSerializer.Serialize(summary, CompactJson);
            using var snapCmd = conn.CreateCommand();
            snapCmd.CommandText = """
                DELETE FROM run_call_summaries WHERE run_id = $1;
                INSERT INTO run_call_summaries(run_id, json) VALUES ($1, $2);
                """;
            snapCmd.Parameters.Add(new DuckDBParameter(runId));
            snapCmd.Parameters.Add(new DuckDBParameter(json));
            snapCmd.ExecuteNonQuery();
        }

        // Delete raw calls, any leftover trace data, and all non-failed bee logs (host/preflight/shutdown have entry < 0 and stay)
        using (var delCmd = conn.CreateCommand())
        {
            delCmd.CommandText = """
                DELETE FROM calls WHERE run_id = $1;
                DELETE FROM trace_spans WHERE run_id = $1;
                DELETE FROM trace_fetches WHERE run_id = $1;
                DELETE FROM logs WHERE run_id = $1 AND entry >= 0 AND is_failed = FALSE;
                """;
            delCmd.Parameters.Add(new DuckDBParameter(runId));
            delCmd.ExecuteNonQuery();
        }

        CapFailedBeeLogsLocked(runId, retention.Tier3MaxFailedBees, retention.Tier3MaxFailedLogLines);

        using (var flagCmd = conn.CreateCommand())
        {
            flagCmd.CommandText = $"UPDATE runs SET trimmed_flags = COALESCE(trimmed_flags, 0) | {(int)RunTrimmedFlags.SummaryOnly} WHERE run_id = $1;";
            flagCmd.Parameters.Add(new DuckDBParameter(runId));
            flagCmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private void CapFailedBeeLogsLocked(string runId, int maxBees, int maxLines)
    {
        var failedBees = new List<(int Sequence, string Error, long LogCount)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT b.sequence, COALESCE(b.error, '') AS err, COUNT(l.id) AS log_cnt
                FROM bees b
                JOIN logs l ON l.run_id = b.run_id AND l.sequence = b.sequence AND l.entry >= 0 AND l.is_failed = TRUE
                WHERE b.run_id = $1
                GROUP BY b.sequence, COALESCE(b.error, '')
                ORDER BY b.sequence ASC;
                """;
            cmd.Parameters.Add(new DuckDBParameter(runId));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                failedBees.Add((r.GetInt32(0), r.GetString(1), Convert.ToInt64(r.GetValue(2))));
        }

        if (failedBees.Count == 0) return;

        var totalLines = failedBees.Sum(x => x.LogCount);
        if (failedBees.Count <= maxBees && totalLines <= maxLines) return;

        var kept = new HashSet<int>();
        var seenErrors = new HashSet<string>(StringComparer.Ordinal);
        long keptLines = 0;

        // Pass 1: prioritize one failed bee per distinct error message
        foreach (var bee in failedBees)
        {
            if (kept.Count >= maxBees) break;
            if (!seenErrors.Add(bee.Error)) continue;
            if (kept.Count > 0 && keptLines + bee.LogCount > maxLines) continue;
            kept.Add(bee.Sequence);
            keptLines += bee.LogCount;
        }

        // Pass 2: fill remaining budget with additional failed bees in sequence order
        foreach (var bee in failedBees)
        {
            if (kept.Count >= maxBees) break;
            if (kept.Contains(bee.Sequence)) continue;
            if (keptLines + bee.LogCount > maxLines) continue;
            kept.Add(bee.Sequence);
            keptLines += bee.LogCount;
        }

        using (var delCmd = conn.CreateCommand())
        {
            if (kept.Count == 0)
            {
                delCmd.CommandText = "DELETE FROM logs WHERE run_id = $1 AND entry >= 0 AND is_failed = TRUE;";
                delCmd.Parameters.Add(new DuckDBParameter(runId));
            }
            else
            {
                var seqList = string.Join(",", kept);
                delCmd.CommandText = $"DELETE FROM logs WHERE run_id = $1 AND entry >= 0 AND is_failed = TRUE AND sequence NOT IN ({seqList});";
                delCmd.Parameters.Add(new DuckDBParameter(runId));
            }
            delCmd.ExecuteNonQuery();
        }

        // If a single kept bee itself had more lines than maxLines, trim excess lines beyond maxLines
        if (keptLines > maxLines)
        {
            using var trimCmd = conn.CreateCommand();
            trimCmd.CommandText = """
                DELETE FROM logs
                WHERE run_id = $1 AND entry >= 0 AND is_failed = TRUE
                  AND id NOT IN (
                      SELECT id FROM logs
                      WHERE run_id = $1 AND entry >= 0 AND is_failed = TRUE
                      ORDER BY id ASC
                      LIMIT $2
                  );
                """;
            trimCmd.Parameters.Add(new DuckDBParameter(runId));
            trimCmd.Parameters.Add(new DuckDBParameter(maxLines));
            trimCmd.ExecuteNonQuery();
        }
    }

    private void EngageLiveSheddingLocked(int targetStage, long usedBytes, long maxBytes)
    {
        if (targetStage <= liveShedStage || activeRunId is null) return;
        liveShedStage = targetStage;

        var msg = targetStage switch
        {
            1 => $"[Beesharp.Storage] Database logical size ({usedBytes / (1024.0 * 1024.0):F1} MB) exceeded limit ({maxBytes / (1024.0 * 1024.0):F1} MB). Live shedding stage 1: skipping ok bee logs.",
            2 => $"[Beesharp.Storage] Database logical size ({usedBytes / (1024.0 * 1024.0):F1} MB) exceeded 115% of limit ({maxBytes / (1024.0 * 1024.0):F1} MB). Live shedding stage 2: dropping call headers, skipping slow bee logs and traces.",
            _ => $"[Beesharp.Storage] Database logical size ({usedBytes / (1024.0 * 1024.0):F1} MB) exceeded 135% of limit ({maxBytes / (1024.0 * 1024.0):F1} MB). Live shedding stage 3: skipping new bee logs and calls; keeping bee summaries only.",
        };

        logger?.LogWarning("{Message}", msg);

        try
        {
            using var flagCmd = conn.CreateCommand();
            flagCmd.CommandText = $"UPDATE runs SET trimmed_flags = COALESCE(trimmed_flags, 0) | {(int)RunTrimmedFlags.LiveShedding} WHERE run_id = $1;";
            flagCmd.Parameters.Add(new DuckDBParameter(activeRunId));
            flagCmd.ExecuteNonQuery();

            FlushRunLogs([new RunLogOp(activeRunId, ProgramLogEntry.Host, 0, "Warning", msg, null)]);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not record live shedding flag/host log for run {RunId}.", activeRunId);
        }
    }

    private void HandleWriteIoExceptionLocked(IOException ex)
    {
        logger?.LogWarning(ex, "DuckDB write I/O error; engaging stage 3 live shedding to keep the run alive.");
        if (activeRunId is null) return;
        liveShedStage = 3;
        try
        {
            using var flagCmd = conn.CreateCommand();
            flagCmd.CommandText = $"UPDATE runs SET trimmed_flags = COALESCE(trimmed_flags, 0) | {(int)RunTrimmedFlags.LiveShedding} WHERE run_id = $1;";
            flagCmd.Parameters.Add(new DuckDBParameter(activeRunId));
            flagCmd.ExecuteNonQuery();

            FlushRunLogs([new RunLogOp(activeRunId, ProgramLogEntry.Host, 0, "Warning", $"[Beesharp.Storage] Storage write I/O error ({ex.Message}); skipping new bee logs and calls.", null)]);
        }
        catch { /* disk may be completely full */ }
    }

    private CallEndpointsResult? LoadCallSummaryLocked(string runId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT json FROM run_call_summaries WHERE run_id = $1 LIMIT 1;";
        cmd.Parameters.Add(new DuckDBParameter(runId));
        if (cmd.ExecuteScalar() is string json && !string.IsNullOrWhiteSpace(json))
            return JsonSerializer.Deserialize<CallEndpointsResult>(json, CompactJson);
        return null;
    }

    private static CallEndpointsResult FilterCallSummarySnapshot(
        CallEndpointsResult snapshot,
        CallEndpointsQuery query,
        IReadOnlySet<int>? scenarioEntries)
    {
        IEnumerable<CallEndpointSummaryDto> eps = snapshot.Endpoints;
        if (query.Entry is { } entry)
            eps = eps.Where(e => e.Entries.Contains(entry));
        if (scenarioEntries is not null)
            eps = eps.Where(e => e.Entries.Any(scenarioEntries.Contains));
        if (!string.IsNullOrWhiteSpace(query.Endpoint))
            eps = eps.Where(e => string.Equals(e.Endpoint, query.Endpoint, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var needle = query.Search.Trim();
            eps = eps.Where(e => e.Endpoint.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || (e.Host?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        if (query.SlowOnly)
            eps = eps.Where(e => e.SlowCount > 0);
        if (query.FailedOnly)
            eps = eps.Where(e => e.FailedCount > 0);
        if (query.MinMs is { } minMs)
            eps = eps.Where(e => e.MaxMs >= minMs);

        var filtered = eps.ToList();
        return new CallEndpointsResult(
            filtered,
            filtered.Sum(e => (long)e.TotalCount),
            filtered.Sum(e => (long)e.SlowCount),
            filtered.Sum(e => (long)e.FailedCount));
    }

    private bool CheckpointLocked()
    {
        try
        {
            ExecuteSql("CHECKPOINT;");
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "DuckDB CHECKPOINT failed.");
            return false;
        }
    }

    private long GetLogicalUsedBytesLocked()
    {
        if (retention.LogicalSizeOverride is { } fn)
            return fn();
        return ReadDatabaseSizeLocked().UsedBytes;
    }

    private string GetCurrentDatabaseNameLocked()
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT current_database();";
        return cmd.ExecuteScalar() as string ?? "main";
    }

    private static string QuoteIdent(string ident) => $"\"{ident.Replace("\"", "\"\"")}\"";

    private DatabaseSizeInfo ReadDatabaseSizeLocked()
    {
        var currentDb = GetCurrentDatabaseNameLocked();
        long blockSize = 0, totalBlocks = 0, usedBlocks = 0, freeBlocks = 0;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA database_size;";
            using var r = cmd.ExecuteReader();
            var dbNameOrd = r.GetOrdinal("database_name");
            var blockSizeOrd = r.GetOrdinal("block_size");
            var totalBlocksOrd = r.GetOrdinal("total_blocks");
            var usedBlocksOrd = r.GetOrdinal("used_blocks");
            var freeBlocksOrd = r.GetOrdinal("free_blocks");
            while (r.Read())
            {
                blockSize = Convert.ToInt64(r.GetValue(blockSizeOrd));
                totalBlocks = Convert.ToInt64(r.GetValue(totalBlocksOrd));
                usedBlocks = Convert.ToInt64(r.GetValue(usedBlocksOrd));
                freeBlocks = Convert.ToInt64(r.GetValue(freeBlocksOrd));
                if (string.Equals(r.GetString(dbNameOrd), currentDb, StringComparison.OrdinalIgnoreCase))
                    break;
            }
        }

        var walBytes = 0L;
        if (!IsInMemoryPath(DatabasePath))
        {
            var walPath = DatabasePath + ".wal";
            if (File.Exists(walPath))
                walBytes = new FileInfo(walPath).Length;
        }

        return new DatabaseSizeInfo(blockSize, totalBlocks, usedBlocks, freeBlocks, walBytes);
    }

    private long GetPhysicalBytes()
    {
        if (IsInMemoryPath(DatabasePath)) return 0;
        var total = 0L;
        if (File.Exists(DatabasePath)) total += new FileInfo(DatabasePath).Length;
        var walPath = DatabasePath + ".wal";
        if (File.Exists(walPath)) total += new FileInfo(walPath).Length;
        return total;
    }

    private void RecoverStartupFiles()
    {
        if (IsInMemoryPath(DatabasePath)) return;
        var compactPath = DatabasePath + ".compact";
        var bakPath = DatabasePath + ".bak";

        try
        {
            if (File.Exists(compactPath)) File.Delete(compactPath);
            if (File.Exists(compactPath + ".wal")) File.Delete(compactPath + ".wal");
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not clean up leftover compaction file '{CompactPath}'.", compactPath);
        }

        if (!File.Exists(DatabasePath) && File.Exists(bakPath))
        {
            try
            {
                File.Move(bakPath, DatabasePath);
                logger?.LogWarning("Restored DuckDB database from backup '{BakPath}' after interrupted compaction.", bakPath);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to restore DuckDB backup '{BakPath}'.", bakPath);
            }
        }
    }

    private void TryStartupCompactLocked()
    {
        if (retention.MaxSizeBytes is not > 0 || IsInMemoryPath(DatabasePath) || !File.Exists(DatabasePath))
            return;

        CheckpointLocked();

        var maxBytes = retention.MaxSizeBytes.Value;
        var physicalBytes = GetPhysicalBytes();
        if (physicalBytes <= maxBytes) return;

        var dbSize = ReadDatabaseSizeLocked();
        var reclaimableRatio = physicalBytes > 0
            ? Math.Max(dbSize.FreeBlockRatio, Math.Max(0.0, 1.0 - (double)dbSize.UsedBytes / physicalBytes))
            : 0.0;
        if (reclaimableRatio < retention.CompactionMinFreeRatio) return;

        var requiredFreeSpace = (long)(dbSize.UsedBytes * retention.CompactionDiskSpaceFactor);
        var availableFreeSpace = retention.AvailableFreeSpaceOverride?.Invoke() ?? GetAvailableFreeSpace(DatabasePath);
        if (availableFreeSpace < requiredFreeSpace)
        {
            logger?.LogWarning(
                "Skipping DuckDB startup compaction: available free disk space ({AvailMb:F1} MB) is less than required ({ReqMb:F1} MB).",
                availableFreeSpace / (1024.0 * 1024.0), requiredFreeSpace / (1024.0 * 1024.0));
            return;
        }

        var compactPath = DatabasePath + ".compact";
        var bakPath = DatabasePath + ".bak";

        try
        {
            if (File.Exists(compactPath)) File.Delete(compactPath);
            if (File.Exists(compactPath + ".wal")) File.Delete(compactPath + ".wal");

            var currentDb = GetCurrentDatabaseNameLocked();
            var expectedRuns = ScalarCount("SELECT COUNT(*) FROM runs;", []);
            ExecuteSql($"ATTACH '{EscapeSql(compactPath)}' AS compact_db;");
            long copiedRuns;
            try
            {
                ExecuteSql($"COPY FROM DATABASE {QuoteIdent(currentDb)} TO compact_db;");
                ExecuteSql("CHECKPOINT compact_db;");
                copiedRuns = ScalarCount("SELECT COUNT(*) FROM compact_db.runs;", []);
            }
            finally
            {
                try { ExecuteSql("DETACH compact_db;"); } catch { }
            }

            if (copiedRuns != expectedRuns)
            {
                logger?.LogWarning(
                    "Aborting DuckDB startup compaction: run count mismatch (expected {Expected}, copied {Copied}).",
                    expectedRuns, copiedRuns);
                TryDeleteFile(compactPath);
                TryDeleteFile(compactPath + ".wal");
                return;
            }

            conn.Dispose();

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    if (File.Exists(bakPath)) File.Delete(bakPath);
                    File.Replace(compactPath, DatabasePath, bakPath, ignoreMetadataErrors: true);
                    TryDeleteFile(bakPath);
                }
                else
                {
                    File.Move(compactPath, DatabasePath, overwrite: true);
                }
                TryDeleteFile(DatabasePath + ".wal");
                TryDeleteFile(compactPath + ".wal");
            }
            catch (IOException ex)
            {
                logger?.LogWarning(ex, "DuckDB startup compaction file swap failed; keeping original database.");
                TryDeleteFile(compactPath);
                TryDeleteFile(compactPath + ".wal");
                if (!File.Exists(DatabasePath) && File.Exists(bakPath))
                {
                    try { File.Move(bakPath, DatabasePath); } catch { }
                }
            }

            conn = new DuckDBConnection($"Data Source={DatabasePath}");
            conn.Open();
            InitializeSchema();
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "DuckDB startup compaction failed; continuing with existing database.");
            TryDeleteFile(compactPath);
            TryDeleteFile(compactPath + ".wal");
            if (conn.State != System.Data.ConnectionState.Open)
            {
                conn = new DuckDBConnection($"Data Source={DatabasePath}");
                conn.Open();
                InitializeSchema();
            }
        }
    }

    private static bool IsInMemoryPath(string path) =>
        string.IsNullOrWhiteSpace(path) || string.Equals(path, ":memory:", StringComparison.OrdinalIgnoreCase);

    private static long GetAvailableFreeSpace(string filePath)
    {
        try
        {
            var fullPath = Path.GetFullPath(filePath);
            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root))
                return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { }
        return long.MaxValue;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
