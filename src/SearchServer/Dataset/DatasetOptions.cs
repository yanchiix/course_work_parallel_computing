namespace SearchServer.Dataset;

/// <summary>Location of the document collection: a directory tree of <c>.txt</c> files (doc_id = relative path).</summary>
public sealed record DatasetOptions(string Path)
{
    public const string DefaultPath = "/data/dataset";

    public static DatasetOptions FromConfiguration(IConfiguration configuration)
    {
        var path = configuration["DATASET_PATH"];
        return new DatasetOptions(string.IsNullOrWhiteSpace(path) ? DefaultPath : path.Trim());
    }
}
