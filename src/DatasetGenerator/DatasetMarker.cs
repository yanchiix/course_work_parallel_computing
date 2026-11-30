using System.Text.Json;

namespace DatasetGenerator;

/// <summary>
/// Marker file written to the dataset root after a successful generation. If it exists and its
/// parameters match the current settings, generation is skipped.
/// </summary>
internal sealed record DatasetMarker(
    int FormatVersion,
    ulong Seed,
    int Documents,
    long TotalBytesTarget,
    long TotalBytesActual,
    DateTimeOffset GeneratedAt)
{
    public const string FileName = ".dataset.json";

    /// <summary>Exists while generation runs; marks a directory as ours even if generation was interrupted.</summary>
    public const string InProgressFileName = ".dataset.generating";

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public bool Matches(GeneratorSettings settings)
    {
        return FormatVersion == GeneratorSettings.FormatVersion
            && Seed == settings.Seed
            && Documents == settings.Documents
            && TotalBytesTarget == settings.TotalBytes;
    }

    public static DatasetMarker? TryRead(string datasetRoot)
    {
        var path = Path.Combine(datasetRoot, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<DatasetMarker>(File.ReadAllText(path), _jsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Writes the marker atomically (temp file + rename).</summary>
    public void Write(string datasetRoot)
    {
        var path = Path.Combine(datasetRoot, FileName);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(this, _jsonOptions));
        File.Move(tempPath, path, overwrite: true);
    }
}
