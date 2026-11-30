using SearchServer.Collections;

namespace SearchServer.Indexing;

/// <summary>
/// A built index: term → posting list, plus per-document data. Immutable once published by
/// <see cref="IndexService"/>; the term table is still a <see cref="StripedHashTable{TKey,TValue}"/>,
/// so reads stay safe without extra synchronization.
/// </summary>
public sealed class InvertedIndex
{
    public InvertedIndex(
        string datasetPath,
        StripedHashTable<string, List<Posting>> terms,
        string[] documentIds,
        int[] documentLengths,
        long buildTimeMs,
        int threadsUsed)
    {
        DatasetPath = datasetPath;
        Terms = terms;
        DocumentIds = documentIds;
        DocumentLengths = documentLengths;
        BuildTimeMs = buildTimeMs;
        ThreadsUsed = threadsUsed;
    }

    public string DatasetPath { get; }

    public StripedHashTable<string, List<Posting>> Terms { get; }

    /// <summary>doc_id (path relative to the dataset root, '/'-separated) by document index.</summary>
    public string[] DocumentIds { get; }

    /// <summary>Number of indexed tokens by document index.</summary>
    public int[] DocumentLengths { get; }

    public long BuildTimeMs { get; }

    public int ThreadsUsed { get; }

    public int DocumentCount => DocumentIds.Length;
}
