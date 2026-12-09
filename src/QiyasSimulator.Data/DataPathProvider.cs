using QiyasSimulator.Core.Interfaces;

namespace QiyasSimulator.Data;

public sealed class DataPathProvider : IDataPathProvider
{
    public DataPathProvider(string? customRootDirectory = null)
    {
        DataRootDirectory = customRootDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "QiyasSimulator",
                "Data");

        DatabasePath = Path.Combine(DataRootDirectory, "qiyas.db");
        DiagramsDirectory = Path.Combine(DataRootDirectory, "Assets", "Diagrams");
        AudioDirectory = Path.Combine(DataRootDirectory, "Assets", "Audio");
        TempWorkspaceDirectory = Path.Combine(DataRootDirectory, "Temp");

        Directory.CreateDirectory(DataRootDirectory);
        Directory.CreateDirectory(DiagramsDirectory);
        Directory.CreateDirectory(AudioDirectory);
        Directory.CreateDirectory(TempWorkspaceDirectory);
    }

    public string DataRootDirectory { get; }
    public string DatabasePath { get; }
    public string DiagramsDirectory { get; }
    public string AudioDirectory { get; }
    public string TempWorkspaceDirectory { get; }

    public string ResolveAssetFullPath(string? relativeOrFullPath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrFullPath))
            return string.Empty;

        if (Path.IsPathRooted(relativeOrFullPath))
            return relativeOrFullPath;

        // Supports both "Data\Assets\..." and "Assets\..." relative paths
        string trimmed = relativeOrFullPath.TrimStart('\\', '/');
        if (trimmed.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[5..];
        }

        return Path.Combine(DataRootDirectory, trimmed);
    }

    public string MakeRelativeAssetPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return string.Empty;

        string normalizedRoot = Path.GetFullPath(DataRootDirectory).TrimEnd('\\', '/');
        string normalizedFull = Path.GetFullPath(fullPath);

        if (normalizedFull.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            string relInsideData = Path.GetRelativePath(normalizedRoot, normalizedFull);
            return Path.Combine("Data", relInsideData);
        }

        return fullPath;
    }
}
