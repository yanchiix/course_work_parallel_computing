using SearchServer.Dataset;

namespace SearchServer.Indexing;

public sealed class IndexBuildInProgressException : InvalidOperationException
{
    public IndexBuildInProgressException()
        : base("An index build is already in progress.")
    {
    }
}

/// <summary>
/// Owns the current index. A new index is built on the side and published with a single reference write,
/// so searches keep using the previous index until the new one is complete.
/// </summary>
/// <remarks>
/// <c>_current</c> is read and written with <see cref="Volatile"/>; <c>_building</c> (0/1) is a try-lock
/// taken with <see cref="Interlocked.CompareExchange(ref int, int, int)"/> so that only one build runs at a time.
/// </remarks>
public sealed class IndexService
{
    public const int MinThreads = 1;
    public const int MaxThreads = 64;

    private readonly DatasetOptions _dataset;
    private readonly IndexBuilder _builder;
    private readonly ILogger<IndexService> _logger;

    private InvertedIndex? _current;
    private int _building;

    public IndexService(DatasetOptions dataset, IndexBuilder builder, ILogger<IndexService> logger)
    {
        _dataset = dataset;
        _builder = builder;
        _logger = logger;
    }

    /// <summary>The latest complete index, or <c>null</c> before the first build.</summary>
    public InvertedIndex? Current => Volatile.Read(ref _current);

    /// <summary>True while a build is running (the startup one or one requested through the API).</summary>
    public bool IsBuilding => Volatile.Read(ref _building) != 0;

    /// <exception cref="IndexBuildInProgressException">Another build is running.</exception>
    public InvertedIndex Build(int threads)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threads, MinThreads);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(threads, MaxThreads);

        if (Interlocked.CompareExchange(ref _building, 1, 0) != 0)
        {
            throw new IndexBuildInProgressException();
        }

        try
        {
            _logger.LogInformation("Building index from {DatasetPath} on {Threads} threads", _dataset.Path, threads);
            var index = _builder.Build(_dataset.Path, threads);
            Volatile.Write(ref _current, index);

            // Outside the measured build time: postings count and the live heap after a full collection,
            // i.e. the memory actually held by the index (the previous index is unreachable by now).
            var postings = index.Terms.ToArray().Sum(entry => (long)entry.Value.Count);
            _logger.LogInformation(
                "Index built: {Documents} documents, {Terms} terms, {Postings} postings in {TimeMs} ms on {Threads} threads; "
                + "live managed heap {HeapMb} MB",
                index.DocumentCount,
                index.Terms.Count,
                postings,
                index.BuildTimeMs,
                index.ThreadsUsed,
                GC.GetTotalMemory(forceFullCollection: true) / (1024 * 1024));
            return index;
        }
        finally
        {
            Volatile.Write(ref _building, 0);
        }
    }
}
