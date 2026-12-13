using System.Globalization;

namespace SearchServer.Indexing;

/// <summary>Settings of the automatic index build at startup, from <c>INDEX_THREADS</c>.</summary>
public sealed record IndexOptions(int StartupThreads)
{
    /// <summary>Number of logical cores, limited to what <see cref="IndexService.Build"/> accepts.</summary>
    public static int DefaultThreads => Math.Clamp(Environment.ProcessorCount, IndexService.MinThreads, IndexService.MaxThreads);

    /// <summary>An empty or invalid value means <see cref="DefaultThreads"/>.</summary>
    public static IndexOptions FromConfiguration(IConfiguration configuration)
    {
        var value = configuration["INDEX_THREADS"];
        var valid = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var threads)
            && threads is >= IndexService.MinThreads and <= IndexService.MaxThreads;
        return new IndexOptions(valid ? threads : DefaultThreads);
    }
}
