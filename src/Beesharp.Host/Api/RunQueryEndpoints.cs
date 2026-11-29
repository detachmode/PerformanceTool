using Beesharp.Services;

namespace Beesharp.Api;

/// <summary>
/// Maps read-only HTTP query endpoints for retrieving run summaries and compact bee listings by run identifier
/// (backed by <see cref="RunQueryService"/> so UI cards and CLI queries observe the same data; brain 0049, 0076).
/// All entry, step, and bee sequence indexes are 0-based, matching the rest of <c>/api/runs</c>.
/// </summary>
public static class RunQueryEndpoints
{
    /// <summary>
    /// Maximum number of bee records that can be requested or returned in a single <c>/api/runs/{runId}/bees</c> call (<c>5000</c>).
    /// </summary>
    public const int MaxBeesPerRequest = 5000;

    /// <summary>Maps the read-only run query endpoints onto <paramref name="app"/>.</summary>
    public static IEndpointRouteBuilder MapRunQueryEndpoints(this IEndpointRouteBuilder app)
    {
        // Return summary figures for a live or stored run.
        app.MapGet("/api/runs/{runId}/summary", async (string runId, RunQueryService queries, CancellationToken ct) =>
            await queries.GetRunAsync(runId, ct) is { } run ? Results.Ok(run) : Results.NotFound());

        // ?sequences=1,2,3 returns exactly those bees; otherwise the bees of the run (optionally one entry, one outcome and/or failedStep), failed first, paged.
        app.MapGet("/api/runs/{runId}/bees", async (string runId, string? sequences, int? entry, string? outcome, int? failedStep, int? offset, int? limit, RunQueryService queries, CancellationToken ct) =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(sequences))
                {
                    var wanted = sequences.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).Take(MaxBeesPerRequest).ToList();
                    var found = await queries.GetBeesAsync(runId, wanted, ct);
                    return Results.Ok(new RunBeePageDto(found.Count, found));
                }
                return Results.Ok(await queries.ListBeesAsync(runId, entry, outcome, Math.Max(0, offset ?? 0), Math.Clamp(limit ?? 500, 1, MaxBeesPerRequest), ct, failedStep));
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (FormatException) { return Results.BadRequest(new { error = "sequences must be a comma separated list of numbers." }); }
        });

        return app;
    }
}
