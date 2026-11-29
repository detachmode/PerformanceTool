namespace Beesharp.Services.Storage;

/// <summary>Which run storage to use and where it keeps its file (brain 0046, 0054). The host binds it from <c>Storage:Provider</c> and <c>Storage:DuckDbPath</c>.</summary>
public sealed class StorageOptions
{
    /// <summary>Provider name for persistent DuckDB storage.</summary>
    public const string DuckDb = "DuckDb";

    /// <summary>Provider name for bounded in-memory storage.</summary>
    public const string Memory = "Memory";

    /// <summary>The providers that exist, for messages.</summary>
    public static readonly string[] SupportedProviders = [DuckDb, Memory];

    /// <summary><c>DuckDb</c> (default) or <c>Memory</c> (tests, quick tries; nothing is kept).</summary>
    public string Provider { get; set; } = DuckDb;

    /// <summary>The DuckDB file. Relative paths start at <see cref="Root"/>. Default: <c>data/beesharp.duckdb</c>.</summary>
    public string? DuckDbPath { get; set; }

    /// <summary>
    /// Optional maximum database size in megabytes (<c>Storage:MaxSizeMb</c> / <c>Storage__MaxSizeMb</c>, brain 0077).
    /// When <see langword="null"/> or <c>&lt;= 0</c>, database size is unlimited.
    /// </summary>
    public long? MaxSizeMb { get; set; }

    /// <summary>The folder relative paths start from (the host's content root). Default: the current directory.</summary>
    public string Root { get; set; } = Directory.GetCurrentDirectory();

    /// <summary>Returns <see cref="MaxSizeMb"/> converted to bytes, or <see langword="null"/> when unlimited (<see langword="null"/> or <c>&lt;= 0</c>).</summary>
    /// <returns>The maximum database size in bytes, or <see langword="null"/> if unlimited.</returns>
    public long? ResolveMaxSizeBytes() => MaxSizeMb is > 0 ? checked(MaxSizeMb.Value * 1024L * 1024L) : null;

    /// <summary>The normalized provider name; throws <see cref="NotSupportedException"/> naming the supported providers for anything else (SQLite was dropped, brain 0054).</summary>
    /// <returns>The canonical provider name (<see cref="DuckDb"/> or <see cref="Memory"/>).</returns>
    /// <exception cref="NotSupportedException">Thrown when <see cref="Provider"/> is not a supported provider.</exception>
    public string ResolveProvider()
    {
        var provider = string.IsNullOrWhiteSpace(Provider) ? DuckDb : Provider.Trim();
        foreach (var known in SupportedProviders)
            if (string.Equals(provider, known, StringComparison.OrdinalIgnoreCase)) return known;
        throw new NotSupportedException(
            $"Storage provider '{provider}' is not supported. Supported providers: {string.Join(", ", SupportedProviders)}. " +
            "SQLite storage was removed: set \"Storage:Provider\" to DuckDb or Memory. Runs kept in an old SQLite file are not read anymore.");
    }

    /// <summary>Resolves <see cref="DuckDbPath"/> to an absolute file path under <see cref="Root"/>, defaulting to <c>data/beesharp.duckdb</c>.</summary>
    /// <returns>The absolute path to the DuckDB database file.</returns>
    public string ResolveDuckDbPath() =>
        string.IsNullOrWhiteSpace(DuckDbPath)
            ? Path.Combine(Root, "data", "beesharp.duckdb")
            : Path.IsPathRooted(DuckDbPath) ? DuckDbPath : Path.Combine(Root, DuckDbPath);
}
