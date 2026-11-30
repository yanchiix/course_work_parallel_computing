using System.Diagnostics;
using DatasetGenerator;

// Exit codes: 0 - dataset ready (generated or reused), 1 - invalid configuration,
// 2 - output directory contains foreign files, 3 - generation failed.

GeneratorSettings settings;
try
{
    settings = GeneratorSettings.FromEnvironment();
}
catch (ArgumentException exception)
{
    Console.Error.WriteLine($"Invalid configuration: {exception.Message}");
    return 1;
}

Console.WriteLine($"Dataset path:      {settings.OutputPath}");
Console.WriteLine($"Documents:         {settings.Documents:N0}");
Console.WriteLine($"Target size:       {settings.TotalBytes:N0} bytes ({settings.TotalBytes / (1024.0 * 1024.0):N1} MiB)");
Console.WriteLine($"Seed:              {settings.Seed}");
Console.WriteLine($"Threads:           {settings.Threads}");

if (settings.Documents < 10_000 || settings.TotalBytes < 1_000_000_000)
{
    Console.WriteLine("Warning: below the coursework minimum (10 000 documents, 1 GB).");
}

Directory.CreateDirectory(settings.OutputPath);

var existing = DatasetMarker.TryRead(settings.OutputPath);
if (existing is not null && existing.Matches(settings))
{
    Console.WriteLine(
        $"Dataset already present (generated {existing.GeneratedAt:u}, {existing.Documents:N0} documents, "
        + $"{existing.TotalBytesActual:N0} bytes). Skipping generation.");
    return 0;
}

var inProgressMarker = Path.Combine(settings.OutputPath, DatasetMarker.InProgressFileName);
if (Directory.EnumerateFileSystemEntries(settings.OutputPath).Any())
{
    if (existing is null && !File.Exists(inProgressMarker))
    {
        Console.Error.WriteLine(
            $"Directory '{settings.OutputPath}' is not empty and was not created by this generator. Refusing to overwrite it.");
        return 2;
    }

    Console.WriteLine(existing is null
        ? "Removing an incomplete dataset from an interrupted run."
        : "Existing dataset was generated with different parameters. Regenerating.");
    ClearDirectory(settings.OutputPath);
}

File.WriteAllText(inProgressMarker, string.Empty);

Console.WriteLine("Generating...");
var stopwatch = Stopwatch.StartNew();
long totalBytes;
try
{
    totalBytes = new DatasetBuilder(settings, new TextGenerator(Vocabulary.CreateDefault())).Run();
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine($"{exception.Message} {exception.InnerException}");
    return 3;
}

new DatasetMarker(
    GeneratorSettings.FormatVersion,
    settings.Seed,
    settings.Documents,
    settings.TotalBytes,
    totalBytes,
    DateTimeOffset.UtcNow).Write(settings.OutputPath);
File.Delete(inProgressMarker);

Console.WriteLine(
    $"Done: {settings.Documents:N0} documents, {totalBytes:N0} bytes ({totalBytes / (1024.0 * 1024.0):N1} MiB) "
    + $"in {stopwatch.Elapsed.TotalSeconds:N1} s.");
return 0;

static void ClearDirectory(string path)
{
    // The directory itself may be a volume mount point, so only its contents are removed.
    foreach (var directory in Directory.EnumerateDirectories(path))
    {
        Directory.Delete(directory, recursive: true);
    }

    foreach (var file in Directory.EnumerateFiles(path))
    {
        File.Delete(file);
    }
}
