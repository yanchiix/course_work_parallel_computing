namespace DatasetGenerator;

/// <summary>
/// SplitMix64 pseudo-random generator. Used instead of <see cref="Random"/> because its output
/// is fixed by the algorithm, so the dataset is identical on every platform and .NET version.
/// Not thread-safe: every document gets its own instance.
/// </summary>
internal sealed class SplitMix64
{
    private const ulong GoldenGamma = 0x9E3779B97F4A7C15UL;

    private ulong _state;

    public SplitMix64(ulong seed)
    {
        _state = seed;
    }

    /// <summary>Derives an independent seed for stream <paramref name="stream"/> of the global seed.</summary>
    public static ulong Derive(ulong seed, ulong stream)
    {
        return Mix(seed + (stream * GoldenGamma));
    }

    public ulong NextUInt64()
    {
        _state += GoldenGamma;
        return Mix(_state);
    }

    /// <summary>Returns a value in <c>[0, maxExclusive)</c>.</summary>
    public int Next(int maxExclusive)
    {
        return (int)(NextUInt64() % (ulong)maxExclusive);
    }

    /// <summary>Returns a value in <c>[minInclusive, maxExclusive)</c>.</summary>
    public int Next(int minInclusive, int maxExclusive)
    {
        return minInclusive + Next(maxExclusive - minInclusive);
    }

    /// <summary>Returns a value in <c>[0, 1)</c>.</summary>
    public double NextDouble()
    {
        return (NextUInt64() >> 11) * (1.0 / (1UL << 53));
    }

    public bool Chance(double probability)
    {
        return NextDouble() < probability;
    }

    public T Pick<T>(T[] items)
    {
        return items[Next(items.Length)];
    }

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
