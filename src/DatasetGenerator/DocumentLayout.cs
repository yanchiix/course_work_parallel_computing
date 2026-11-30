namespace DatasetGenerator;

/// <summary>
/// Maps a document index to its relative path: <c>NNN/NN/NNNNNNN.txt</c>, at most 100 files per leaf
/// directory and 100 leaf directories per top-level directory. The relative path (with '/') is the doc_id.
/// </summary>
internal static class DocumentLayout
{
    public const int FilesPerDirectory = 100;
    public const int DirectoriesPerGroup = 100;

    public static string RelativeDirectory(int index)
    {
        var group = index / (FilesPerDirectory * DirectoriesPerGroup);
        var directory = index / FilesPerDirectory % DirectoriesPerGroup;
        return $"{group:D3}/{directory:D2}";
    }

    public static string FileName(int index)
    {
        return $"{index:D7}.txt";
    }

    public static string RelativePath(int index)
    {
        return $"{RelativeDirectory(index)}/{FileName(index)}";
    }
}
