namespace SearchServer.Indexing;

/// <summary>One entry of a posting list: the document (index into <see cref="InvertedIndex.DocumentIds"/>) and the term frequency in it.</summary>
public readonly record struct Posting(int DocumentIndex, int Frequency);
