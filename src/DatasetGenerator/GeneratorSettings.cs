using System.Globalization;

namespace DatasetGenerator;

/// <summary>Generation parameters, read from environment variables.</summary>
internal sealed record GeneratorSettings(string OutputPath, int Documents, long TotalBytes, ulong Seed, int Threads)
{
    /// <summary>
    /// Version of the generation algorithm and vocabulary. Bump it whenever the output for the same
    /// parameters changes, so that an existing dataset is regenerated instead of reused.
    /// </summary>
    public const int FormatVersion = 1;

    public const string DefaultOutputPath = "/data/dataset";
    public const int DefaultDocuments = 20_000;
    public const long DefaultTotalBytes = 1L << 30; // 1 GiB
    public const ulong DefaultSeed = 42;

    /// <summary>Lower bound on a single document; the generator always writes at least a title and a paragraph.</summary>
    public const int MinDocumentBytes = 512;

    /// <summary>Upper bound on the average document so that one document fits into a single string.</summary>
    public const long MaxAverageDocumentBytes = 64L << 20;

    public static GeneratorSettings FromEnvironment()
    {
        var outputPath = ReadString("DATASET_PATH", DefaultOutputPath);
        var documents = ReadInt("DATASET_DOCUMENTS", DefaultDocuments);
        var totalBytes = ReadLong("DATASET_TOTAL_BYTES", DefaultTotalBytes);
        var seed = ReadULong("DATASET_SEED", DefaultSeed);
        var threads = ReadInt("DATASET_THREADS", Environment.ProcessorCount);

        if (documents < 1)
        {
            throw new ArgumentException("DATASET_DOCUMENTS must be at least 1.");
        }

        if (totalBytes < (long)documents * MinDocumentBytes)
        {
            throw new ArgumentException(
                $"DATASET_TOTAL_BYTES must be at least {MinDocumentBytes} bytes per document ({(long)documents * MinDocumentBytes}).");
        }

        if (totalBytes / documents > MaxAverageDocumentBytes)
        {
            throw new ArgumentException($"Average document size must not exceed {MaxAverageDocumentBytes} bytes.");
        }

        if (threads < 1)
        {
            throw new ArgumentException("DATASET_THREADS must be at least 1.");
        }

        return new GeneratorSettings(outputPath, documents, totalBytes, seed, threads);
    }

    private static string ReadString(string name, string defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
    }

    private static int ReadInt(string name, int defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : throw new ArgumentException($"{name} must be an integer, got '{value}'.");
    }

    private static long ReadLong(string name, long defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : throw new ArgumentException($"{name} must be an integer, got '{value}'.");
    }

    private static ulong ReadULong(string name, ulong defaultValue)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        return ulong.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : throw new ArgumentException($"{name} must be a non-negative integer, got '{value}'.");
    }
}
