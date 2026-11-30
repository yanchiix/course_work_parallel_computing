using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using SearchServer.Collections;
using SearchServer.Threading;

namespace SearchServer.Indexing;

/// <summary>
/// Builds an <see cref="InvertedIndex"/> in parallel on a <see cref="FixedThreadPool"/>: documents are split
/// into batches, each batch is one pool task that tokenizes its files and flushes aggregated postings into
/// the shared <see cref="StripedHashTable{TKey,TValue}"/>. Thread-safe: no shared mutable state between builds.
/// </summary>
public sealed class IndexBuilder
{
    /// <summary>Documents per task: enough to amortize the per-term flush, small enough to balance the threads.</summary>
    public const int BatchSize = 32;

    private const int SegmentCount = 256;
    private const int InitialTermCapacity = 4096;
    private const int InitialReadBufferSize = 128 * 1024;

    public InvertedIndex Build(string datasetPath, int threads)
    {
        var stopwatch = Stopwatch.StartNew();

        var (documentIds, paths) = EnumerateDocuments(datasetPath);
        var terms = new StripedHashTable<string, List<Posting>>(SegmentCount, InitialTermCapacity, StringComparer.Ordinal);

        // Each document index is written by exactly one task; WaitAll (a monitor) publishes the writes.
        var lengths = new int[documentIds.Length];

        using (var pool = new FixedThreadPool(threads, "index-worker"))
        {
            for (var start = 0; start < paths.Length; start += BatchSize)
            {
                var batchStart = start;
                var batchEnd = Math.Min(start + BatchSize, paths.Length);
                pool.Enqueue(() => IndexBatch(paths, batchStart, batchEnd, terms, lengths));
            }

            pool.WaitAll();
        }

        stopwatch.Stop();
        return new InvertedIndex(datasetPath, terms, documentIds, lengths, stopwatch.ElapsedMilliseconds, threads);
    }

    /// <summary>
    /// All <c>*.txt</c> files under <paramref name="datasetPath"/>, sorted by doc_id (relative path with '/').
    /// Files and directories whose name starts with '.' are service files and are skipped.
    /// </summary>
    private static (string[] DocumentIds, string[] Paths) EnumerateDocuments(string datasetPath)
    {
        var root = Path.GetFullPath(datasetPath);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Dataset directory '{root}' does not exist.");
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchType = MatchType.Simple,

            // On Linux .NET treats dot-files as hidden; skip them explicitly below instead.
            AttributesToSkip = 0,
        };

        var documents = new List<(string Id, string Path)>();
        foreach (var path in Directory.EnumerateFiles(root, "*.txt", options))
        {
            var id = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (id.StartsWith('.') || id.Contains("/.", StringComparison.Ordinal))
            {
                continue;
            }

            documents.Add((id, path));
        }

        documents.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
        return ([.. documents.Select(d => d.Id)], [.. documents.Select(d => d.Path)]);
    }

    private static void IndexBatch(
        string[] paths,
        int start,
        int end,
        StripedHashTable<string, List<Posting>> terms,
        int[] lengths)
    {
        var collector = new BatchTermCollector();
        var buffer = new byte[InitialReadBufferSize];
        for (var i = start; i < end; i++)
        {
            var size = ReadFile(paths[i], ref buffer);
            lengths[i] = collector.AddDocument(i, buffer.AsSpan(0, size));
        }

        collector.FlushTo(terms);
    }

    private static int ReadFile(string path, ref byte[] buffer)
    {
        using SafeFileHandle handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.SequentialScan);
        var length = RandomAccess.GetLength(handle);
        if (length > Array.MaxLength)
        {
            throw new IOException($"Document '{path}' is too large ({length} bytes).");
        }

        if (buffer.Length < length)
        {
            buffer = new byte[Math.Max(length, buffer.Length * 2L)];
        }

        var total = 0;
        while (total < length)
        {
            var read = RandomAccess.Read(handle, buffer.AsSpan(total, (int)length - total), total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
