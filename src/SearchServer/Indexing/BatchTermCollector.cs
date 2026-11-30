using System.Runtime.InteropServices;
using SearchServer.Collections;

namespace SearchServer.Indexing;

/// <summary>
/// Collects postings for a batch of documents locally, then writes them to the shared index in one
/// <see cref="StripedHashTable{TKey,TValue}.AddOrUpdate{TState}"/> call per distinct term.
/// The dataset has a small vocabulary, so writing every token to the shared table would make all threads
/// fight for the same few locks; aggregating per batch turns millions of lock acquisitions into thousands.
/// </summary>
/// <remarks>
/// Not thread-safe: one instance per task. Tokens are looked up straight from the file bytes
/// (own open-addressing table keyed by the lower-cased bytes), so the hot loop allocates nothing;
/// a string is created only the first time a term is seen in the batch.
/// </remarks>
internal sealed class BatchTermCollector
{
    private const uint FnvOffset = 2166136261;
    private const uint FnvPrime = 16777619;

    private readonly List<Entry> _entries = [];
    private readonly List<Entry> _touched = [];
    private Entry?[] _slots = new Entry?[2048];

    /// <summary>
    /// Tokenizes <paramref name="text"/> (ASCII/UTF-8 bytes, lower-cased in place) and records one posting
    /// per distinct term. Returns the number of indexed tokens (document length).
    /// </summary>
    public int AddDocument(int documentIndex, Span<byte> text)
    {
        var length = 0;
        var i = 0;
        while (i < text.Length)
        {
            if (!IsLatinLetter(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            var hash = FnvOffset;
            while (i < text.Length && IsLatinLetter(text[i]))
            {
                var lower = (byte)(text[i] | 0x20);
                text[i] = lower;
                hash = (hash ^ lower) * FnvPrime;
                i++;
            }

            var entry = FindOrAdd(text[start..i], (int)(hash & int.MaxValue));
            if (entry.Ignored)
            {
                continue;
            }

            if (entry.Frequency++ == 0)
            {
                _touched.Add(entry);
            }

            length++;
        }

        foreach (var entry in _touched)
        {
            entry.Postings.Add(new Posting(documentIndex, entry.Frequency));
            entry.Frequency = 0;
        }

        _touched.Clear();
        return length;
    }

    /// <summary>Appends the batch's postings to <paramref name="index"/>: one segment-lock acquisition per term.</summary>
    public void FlushTo(StripedHashTable<string, List<Posting>> index)
    {
        foreach (var entry in _entries)
        {
            if (entry.Postings.Count == 0)
            {
                continue;
            }

            index.AddOrUpdate(
                entry.Term,
                entry.Postings,
                static postings => new List<Posting>(postings),
                static (target, postings) => target.AddRange(CollectionsMarshal.AsSpan(postings)));
            entry.Postings.Clear();
        }
    }

    private static bool IsLatinLetter(byte b)
    {
        return (uint)((b | 0x20) - 'a') <= 'z' - 'a';
    }

    private Entry FindOrAdd(ReadOnlySpan<byte> token, int hash)
    {
        var mask = _slots.Length - 1;
        var slot = hash & mask;
        while (_slots[slot] is { } existing)
        {
            if (existing.Hash == hash && token.SequenceEqual(existing.Key))
            {
                return existing;
            }

            slot = (slot + 1) & mask;
        }

        var key = token.ToArray();
        var term = string.Create(key.Length, key, static (chars, bytes) =>
        {
            for (var i = 0; i < bytes.Length; i++)
            {
                chars[i] = (char)bytes[i];
            }
        });

        var entry = new Entry(key, hash, term, Tokenizer.IsIgnored(term));
        _slots[slot] = entry;
        _entries.Add(entry);

        // Keep the load factor at most 1/2 so probe chains stay short.
        if (_entries.Count * 2 > _slots.Length)
        {
            Rehash();
        }

        return entry;
    }

    private void Rehash()
    {
        var slots = new Entry?[_slots.Length * 2];
        var mask = slots.Length - 1;
        foreach (var entry in _entries)
        {
            var slot = entry.Hash & mask;
            while (slots[slot] is not null)
            {
                slot = (slot + 1) & mask;
            }

            slots[slot] = entry;
        }

        _slots = slots;
    }

    private sealed class Entry
    {
        public Entry(byte[] key, int hash, string term, bool ignored)
        {
            Key = key;
            Hash = hash;
            Term = term;
            Ignored = ignored;
        }

        public byte[] Key { get; }

        public int Hash { get; }

        public string Term { get; }

        /// <summary>Stop word or too short: counted as seen, never indexed.</summary>
        public bool Ignored { get; }

        /// <summary>Occurrences in the current document.</summary>
        public int Frequency { get; set; }

        public List<Posting> Postings { get; } = [];
    }
}
