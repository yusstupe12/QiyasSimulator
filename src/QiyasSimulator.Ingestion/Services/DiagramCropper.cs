using QiyasSimulator.Core.Interfaces;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace QiyasSimulator.Ingestion.Services;

public sealed class DiagramCropper
{
    private readonly IDataPathProvider _paths;

    public DiagramCropper(IDataPathProvider paths)
    {
        _paths = paths;
    }

    /// <summary>
    /// Detects when a small VLM falsely boxed only a small promotional publisher/book-stack logo
    /// in the far-left corner of a wide horizontal question card (common in Qiyas bank PDFs).
    /// </summary>
    public static bool IsLikelyPublisherLogoBbox(int ymin, int xmin, int ymax, int xmax, int masterWidth, int masterHeight)
    {
        int nYMin = Math.Clamp(Math.Min(ymin, ymax), 0, 1000);
        int nYMax = Math.Clamp(Math.Max(ymin, ymax), 0, 1000);
        int nXMin = Math.Clamp(Math.Min(xmin, xmax), 0, 1000);
        int nXMax = Math.Clamp(Math.Max(xmin, xmax), 0, 1000);

        int boxW = nXMax - nXMin;
        int boxH = nYMax - nYMin;

        // Degenerate / tiny sliver
        if (boxW < 35 || boxH < 35) return true;

        // Entire card boxed as a diagram (VLM boxed the whole question card)
        if (boxW > 900 && boxH > 850) return true;

        // Far-left corner publisher book-stack logo on a wide horizontal card
        bool isWideCard = masterWidth > masterHeight * 1.45;
        if (isWideCard && nXMin <= 45 && nXMax <= 215 && nYMin <= 140 && nYMax <= 620)
            return true;

        return false;
    }

    /// <summary>
    /// Maps normalized [ymin, xmin, ymax, xmax] (0..1000) onto the 300 DPI master image,
    /// adds a 12px safety margin, crops with ImageSharp, saves to Data\Assets\Diagrams\{guid}.png,
    /// and returns the relative asset path for SQLite persistence.
    /// </summary>
    public string? CropFromNormalizedBbox(
        string masterImagePath,
        int ymin,
        int xmin,
        int ymax,
        int xmax,
        int safetyMarginPx = 12,
        string? existingRelativePathToOverwrite = null)
    {
        if (string.IsNullOrWhiteSpace(masterImagePath) || !File.Exists(masterImagePath))
            return null;

        int nYMin = Math.Clamp(Math.Min(ymin, ymax), 0, 1000);
        int nYMax = Math.Clamp(Math.Max(ymin, ymax), 0, 1000);
        int nXMin = Math.Clamp(Math.Min(xmin, xmax), 0, 1000);
        int nXMax = Math.Clamp(Math.Max(xmin, xmax), 0, 1000);

        if (nYMax - nYMin < 10 || nXMax - nXMin < 10)
            return null;

        using var master = Image.Load(masterImagePath);

        int pxX1 = Math.Max(0, (int)Math.Round(nXMin / 1000.0 * master.Width) - safetyMarginPx);
        int pxY1 = Math.Max(0, (int)Math.Round(nYMin / 1000.0 * master.Height) - safetyMarginPx);
        int pxX2 = Math.Min(master.Width, (int)Math.Round(nXMax / 1000.0 * master.Width) + safetyMarginPx);
        int pxY2 = Math.Min(master.Height, (int)Math.Round(nYMax / 1000.0 * master.Height) + safetyMarginPx);

        int cropW = pxX2 - pxX1;
        int cropH = pxY2 - pxY1;
        if (cropW < 8 || cropH < 8)
            return null;

        string targetFullPath;
        if (!string.IsNullOrWhiteSpace(existingRelativePathToOverwrite))
        {
            targetFullPath = _paths.ResolveAssetFullPath(existingRelativePathToOverwrite);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFullPath)!);
        }
        else
        {
            targetFullPath = Path.Combine(_paths.DiagramsDirectory, $"{Guid.NewGuid():N}.png");
        }

        using var cropped = master.Clone(ctx => ctx.Crop(new Rectangle(pxX1, pxY1, cropW, cropH)));
        cropped.SaveAsPng(targetFullPath);

        return _paths.MakeRelativeAssetPath(targetFullPath);
    }
}
