using System.Runtime.Versioning;
using PDFtoImage;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Ingestion.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace QiyasSimulator.Ingestion.Services;

[SupportedOSPlatform("windows")]
public sealed class PdfPageRasterizer
{
    private readonly IDataPathProvider _paths;

    public PdfPageRasterizer(IDataPathProvider paths)
    {
        _paths = paths;
    }

    public int GetPageCount(string pdfFilePath)
    {
        using var stream = File.OpenRead(pdfFilePath);
        return Conversion.GetPageCount(stream, leaveOpen: true);
    }

    /// <summary>
    /// Backwards-compatible overload delegating to layout-aware rasterization.
    /// </summary>
    public Task<List<RasterizedTile>> RasterizePagesAsync(
        string pdfFilePath,
        int startPageOneBased,
        int endPageOneBased,
        bool autoSplitTwoColumns,
        int maxInferenceLongestEdgePx = 1280,
        CancellationToken ct = default)
        => RasterizePagesAsync(
            pdfFilePath,
            startPageOneBased,
            endPageOneBased,
            autoSplitTwoColumns ? PageLayoutMode.SplitTwoColumnsRtl : PageLayoutMode.AutoSmartCrop,
            maxInferenceLongestEdgePx,
            cleanFaintWatermarks: true,
            ct);

    /// <summary>
    /// Renders selected PDF pages at 300 DPI, applies intelligent content-box auto-cropping
    /// (stripping running headers/footers and vast blank margins so small 2B VLMs see 3x-5x sharper text),
    /// splits into 2 RTL columns ONLY when explicitly requested or when a true dense 2-column gutter is detected,
    /// and saves clean high-DPI masters + denoised downscaled inference tiles.
    /// </summary>
    public async Task<List<RasterizedTile>> RasterizePagesAsync(
        string pdfFilePath,
        int startPageOneBased,
        int endPageOneBased,
        PageLayoutMode layoutMode,
        int maxInferenceLongestEdgePx = 1280,
        bool cleanFaintWatermarks = true,
        CancellationToken ct = default)
    {
        int totalPages = GetPageCount(pdfFilePath);
        int start = Math.Clamp(startPageOneBased, 1, totalPages);
        int end = Math.Clamp(endPageOneBased, start, totalPages);

        string jobDir = Path.Combine(_paths.TempWorkspaceDirectory, $"pdf_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..28]);
        Directory.CreateDirectory(jobDir);

        var tiles = new List<RasterizedTile>();
        byte[] pdfBytes = await File.ReadAllBytesAsync(pdfFilePath, ct);

        await Task.Run(() =>
        {
            for (int pageNum = start; pageNum <= end; pageNum++)
            {
                ct.ThrowIfCancellationRequested();

                string rawPagePath = Path.Combine(jobDir, $"p{pageNum:D4}_raw_300dpi.png");
                using (var ms = new MemoryStream(pdfBytes, writable: false))
                {
                    Conversion.SavePng(
                        rawPagePath,
                        ms,
                        page: pageNum - 1,
                        leaveOpen: true,
                        options: new RenderOptions(Dpi: 300));
                }

                using var rawImage = Image.Load<Rgba32>(rawPagePath);
                var pageTiles = ProcessSinglePageImage(
                    rawImage,
                    jobDir,
                    filePrefix: $"p{pageNum:D4}",
                    pageNumber: pageNum,
                    displayBaseLabel: $"صفحة {pageNum}",
                    layoutMode: layoutMode,
                    maxInferenceLongestEdgePx: maxInferenceLongestEdgePx,
                    cleanFaintWatermarks: cleanFaintWatermarks);

                tiles.AddRange(pageTiles);

                // Clean up temporary full uncropped raw PNG if cropped master(s) were written separately
                if (pageTiles.All(t => !string.Equals(t.MasterImagePath, rawPagePath, StringComparison.OrdinalIgnoreCase)))
                {
                    try { File.Delete(rawPagePath); } catch { }
                }
            }
        }, ct);

        return tiles;
    }

    public Task<List<RasterizedTile>> PrepareImageFilesAsync(
        IEnumerable<string> imageFilePaths,
        bool autoSplitTwoColumns,
        int maxInferenceLongestEdgePx = 1280,
        CancellationToken ct = default)
        => PrepareImageFilesAsync(
            imageFilePaths,
            autoSplitTwoColumns ? PageLayoutMode.SplitTwoColumnsRtl : PageLayoutMode.AutoSmartCrop,
            maxInferenceLongestEdgePx,
            cleanFaintWatermarks: true,
            ct);

    /// <summary>
    /// Prepares direct image files (PNG/JPG/BMP screenshots or book scans) with the same
    /// smart content-box cropping, optional 2-column RTL splitting, and inference-tile denoising.
    /// </summary>
    public async Task<List<RasterizedTile>> PrepareImageFilesAsync(
        IEnumerable<string> imageFilePaths,
        PageLayoutMode layoutMode,
        int maxInferenceLongestEdgePx = 1280,
        bool cleanFaintWatermarks = true,
        CancellationToken ct = default)
    {
        var files = imageFilePaths.Where(File.Exists).ToList();
        var tiles = new List<RasterizedTile>();
        if (files.Count == 0) return tiles;

        string jobDir = Path.Combine(_paths.TempWorkspaceDirectory, $"img_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..28]);
        Directory.CreateDirectory(jobDir);

        await Task.Run(() =>
        {
            for (int idx = 0; idx < files.Count; idx++)
            {
                ct.ThrowIfCancellationRequested();
                int pageNum = idx + 1;
                string srcPath = files[idx];
                string fileName = Path.GetFileNameWithoutExtension(srcPath);

                using var rawImage = Image.Load<Rgba32>(srcPath);
                var pageTiles = ProcessSinglePageImage(
                    rawImage,
                    jobDir,
                    filePrefix: $"img{pageNum:D4}",
                    pageNumber: pageNum,
                    displayBaseLabel: fileName,
                    layoutMode: layoutMode,
                    maxInferenceLongestEdgePx: maxInferenceLongestEdgePx,
                    cleanFaintWatermarks: cleanFaintWatermarks);

                tiles.AddRange(pageTiles);
            }
        }, ct);

        return tiles;
    }

    /// <summary>
    /// Core layout analyzer for a single 300 DPI page or screenshot.
    /// Exposed internally for automated verification.
    /// </summary>
    internal static List<RasterizedTile> ProcessSinglePageImage(
        Image<Rgba32> rawImage,
        string jobDir,
        string filePrefix,
        int pageNumber,
        string displayBaseLabel,
        PageLayoutMode layoutMode,
        int maxInferenceLongestEdgePx,
        bool cleanFaintWatermarks)
    {
        var result = new List<RasterizedTile>();
        int fullW = rawImage.Width;
        int fullH = rawImage.Height;

        // Step 1: Smart tight content-box crop (strips blank margins + running page headers/footers)
        Rectangle contentRect = layoutMode == PageLayoutMode.FullPageNoSplit
            ? DetectSimpleMarginTrimBounds(rawImage)
            : DetectSmartContentBounds(rawImage);

        using var contentImg = (contentRect.Width == fullW && contentRect.Height == fullH)
            ? rawImage.Clone()
            : rawImage.Clone(ctx => ctx.Crop(contentRect));

        int cropW = contentImg.Width;
        int cropH = contentImg.Height;

        // Step 2: Decide whether to split vertically into 2 RTL columns
        int? splitX = null;
        if (layoutMode == PageLayoutMode.SplitTwoColumnsRtl)
        {
            splitX = cropW / 2;
        }
        else if (layoutMode == PageLayoutMode.AutoSmartCrop)
        {
            // Only split automatically if content is genuinely a tall, wide, 2-column layout with a clean vertical gutter.
            // Single centered horizontal question cards (e.g., Al-Monsef / slides) have cropH < 0.52 * fullH and are NEVER split!
            if (cropH >= fullH * 0.52 && cropW >= fullW * 0.60)
            {
                splitX = TryFindTwoColumnGutterX(contentImg);
            }
        }

        if (splitX.HasValue)
        {
            int center = splitX.Value;
            int overlapPx = (int)Math.Round(cropW * 0.035);

            // Column 1: Right Column (RTL 1st)
            int rightX = Math.Max(0, center - overlapPx);
            int rightW = cropW - rightX;
            using (var rightImg = contentImg.Clone(ctx => ctx.Crop(new Rectangle(rightX, 0, rightW, cropH))))
            {
                string rightMaster = Path.Combine(jobDir, $"{filePrefix}_col1_right_300dpi.png");
                rightImg.SaveAsPng(rightMaster);

                var (infPath, infW, infH) = SaveInferenceTile(
                    rightImg,
                    Path.Combine(jobDir, $"{filePrefix}_col1_right_inf.png"),
                    maxInferenceLongestEdgePx,
                    cleanFaintWatermarks);

                result.Add(new RasterizedTile
                {
                    PageNumber = pageNumber,
                    ColumnIndex = 1,
                    ColumnLabel = $"{displayBaseLabel} - العمود الأيمن",
                    MasterImagePath = rightMaster,
                    MasterWidth = rightImg.Width,
                    MasterHeight = rightImg.Height,
                    InferenceImagePath = infPath,
                    InferenceWidth = infW,
                    InferenceHeight = infH
                });
            }

            // Column 2: Left Column (RTL 2nd)
            int leftW = Math.Min(cropW, center + overlapPx);
            using (var leftImg = contentImg.Clone(ctx => ctx.Crop(new Rectangle(0, 0, leftW, cropH))))
            {
                string leftMaster = Path.Combine(jobDir, $"{filePrefix}_col2_left_300dpi.png");
                leftImg.SaveAsPng(leftMaster);

                var (infPath, infW, infH) = SaveInferenceTile(
                    leftImg,
                    Path.Combine(jobDir, $"{filePrefix}_col2_left_inf.png"),
                    maxInferenceLongestEdgePx,
                    cleanFaintWatermarks);

                result.Add(new RasterizedTile
                {
                    PageNumber = pageNumber,
                    ColumnIndex = 2,
                    ColumnLabel = $"{displayBaseLabel} - العمود الأيسر",
                    MasterImagePath = leftMaster,
                    MasterWidth = leftImg.Width,
                    MasterHeight = leftImg.Height,
                    InferenceImagePath = infPath,
                    InferenceWidth = infW,
                    InferenceHeight = infH
                });
            }
        }
        else
        {
            string masterPath = Path.Combine(jobDir, $"{filePrefix}_card_300dpi.png");
            contentImg.SaveAsPng(masterPath);

            var (infPath, infW, infH) = SaveInferenceTile(
                contentImg,
                Path.Combine(jobDir, $"{filePrefix}_card_inf.png"),
                maxInferenceLongestEdgePx,
                cleanFaintWatermarks);

            bool wasTightlyCropped = cropH < fullH * 0.78 || cropW < fullW * 0.85;
            result.Add(new RasterizedTile
            {
                PageNumber = pageNumber,
                ColumnIndex = 0,
                ColumnLabel = wasTightlyCropped ? $"{displayBaseLabel} (بطاقة مقصوصة)" : displayBaseLabel,
                MasterImagePath = masterPath,
                MasterWidth = cropW,
                MasterHeight = cropH,
                InferenceImagePath = infPath,
                InferenceWidth = infW,
                InferenceHeight = infH
            });
        }

        return result;
    }

    /// <summary>
    /// Detects vertical ink bands separated by wide white gaps, strips running top banners and bottom footers
    /// (such as "السؤال ١ من ٥٣" header bars and bottom copyright footers), and returns the tight content rectangle.
    /// </summary>
    internal static Rectangle DetectSmartContentBounds(Image<Rgba32> img)
    {
        int w = img.Width;
        int h = img.Height;
        if (w < 64 || h < 64)
            return new Rectangle(0, 0, w, h);

        int[] rowInk = new int[h];
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                int count = 0;
                for (int x = 0; x < w; x++)
                {
                    if (IsSignificantInkPixel(row[x]))
                        count++;
                }
                rowInk[y] = count;
            }
        });

        int minRowInkPx = Math.Max(4, (int)(w * 0.0025));
        int minGapRows = Math.Max(16, (int)(h * 0.032));

        // Build contiguous vertical ink bands separated by gaps >= minGapRows
        var bands = new List<(int StartY, int EndY, long TotalInk)>();
        int yCursor = 0;
        while (yCursor < h)
        {
            while (yCursor < h && rowInk[yCursor] < minRowInkPx)
                yCursor++;
            if (yCursor >= h) break;

            int bandStart = yCursor;
            int bandEnd = yCursor;
            long totalInk = 0;
            int emptyRun = 0;

            while (yCursor < h)
            {
                if (rowInk[yCursor] >= minRowInkPx)
                {
                    bandEnd = yCursor;
                    totalInk += rowInk[yCursor];
                    emptyRun = 0;
                }
                else
                {
                    emptyRun++;
                    if (emptyRun >= minGapRows)
                        break;
                }
                yCursor++;
            }

            bands.Add((bandStart, bandEnd, totalInk));
        }

        if (bands.Count == 0)
            return new Rectangle(0, 0, w, h);

        // Strip running top banner if thin (<= 11% height), starts near top (<= 5%), and followed by a large white gap
        if (bands.Count >= 2)
        {
            var top = bands[0];
            int topHeight = top.EndY - top.StartY + 1;
            int gapAfterTop = bands[1].StartY - top.EndY;
            if (top.StartY <= h * 0.05 && topHeight <= h * 0.11 && gapAfterTop >= h * 0.035)
            {
                bands.RemoveAt(0);
            }
        }

        // Strip running bottom footer if thin (<= 5.5% height), sits near bottom (>= 91%), and preceded by a large white gap
        if (bands.Count >= 2)
        {
            var bottom = bands[^1];
            int bottomHeight = bottom.EndY - bottom.StartY + 1;
            int gapBeforeBottom = bottom.StartY - bands[^2].EndY;
            if (bottom.EndY >= h * 0.91 && bottomHeight <= h * 0.055 && gapBeforeBottom >= h * 0.035)
            {
                bands.RemoveAt(bands.Count - 1);
            }
        }

        int bodyY1 = bands[0].StartY;
        int bodyY2 = bands[^1].EndY;

        return ComputeTightHorizontalBounds(img, bodyY1, bodyY2);
    }

    private static Rectangle DetectSimpleMarginTrimBounds(Image<Rgba32> img)
    {
        int w = img.Width;
        int h = img.Height;
        int minY = h, maxY = -1;
        int minRowInkPx = Math.Max(4, (int)(w * 0.002));

        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                int count = 0;
                for (int x = 0; x < w; x++)
                {
                    if (IsSignificantInkPixel(row[x]))
                        count++;
                }
                if (count >= minRowInkPx)
                {
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        });

        if (maxY <= minY)
            return new Rectangle(0, 0, w, h);

        return ComputeTightHorizontalBounds(img, minY, maxY);
    }

    private static Rectangle ComputeTightHorizontalBounds(Image<Rgba32> img, int bodyY1, int bodyY2)
    {
        int w = img.Width;
        int h = img.Height;
        int[] colInk = new int[w];

        img.ProcessPixelRows(accessor =>
        {
            for (int y = bodyY1; y <= bodyY2; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    if (IsSignificantInkPixel(row[x]))
                        colInk[x]++;
                }
            }
        });

        int bodyH = Math.Max(1, bodyY2 - bodyY1 + 1);
        int minColInkPx = Math.Max(3, (int)(bodyH * 0.004));

        int minX = 0;
        while (minX < w && colInk[minX] < minColInkPx) minX++;

        int maxX = w - 1;
        while (maxX > minX && colInk[maxX] < minColInkPx) maxX--;

        if (maxX - minX < w * 0.12)
        {
            minX = 0;
            maxX = w - 1;
        }

        // Add comfortable padding (~1.2% of page width/height, min 18px at 300 DPI)
        int padX = Math.Clamp((int)(w * 0.012), 14, 36);
        int padY = Math.Clamp((int)(h * 0.012), 14, 36);

        int x1 = Math.Max(0, minX - padX);
        int y1 = Math.Max(0, bodyY1 - padY);
        int x2 = Math.Min(w - 1, maxX + padX);
        int y2 = Math.Min(h - 1, bodyY2 + padY);

        return new Rectangle(x1, y1, Math.Max(1, x2 - x1 + 1), Math.Max(1, y2 - y1 + 1));
    }

    /// <summary>
    /// Searches the middle horizontal band (42%..58% of width) for a clean vertical whitespace gutter
    /// (allowing an optional thin center vertical rule) with substantial content on both left and right halves.
    /// </summary>
    internal static int? TryFindTwoColumnGutterX(Image<Rgba32> contentImg)
    {
        int w = contentImg.Width;
        int h = contentImg.Height;
        if (w < 200 || h < 200) return null;

        int[] colInk = new int[w];
        int leftActiveRows = 0;
        int rightActiveRows = 0;
        int anyActiveRows = 0;
        int mid = w / 2;

        contentImg.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                int leftCount = 0;
                int rightCount = 0;
                for (int x = 0; x < w; x++)
                {
                    if (IsSignificantInkPixel(row[x]))
                    {
                        colInk[x]++;
                        if (x < mid - w * 0.06) leftCount++;
                        else if (x > mid + w * 0.06) rightCount++;
                    }
                }
                bool hasLeft = leftCount >= 6;
                bool hasRight = rightCount >= 6;
                if (hasLeft) leftActiveRows++;
                if (hasRight) rightActiveRows++;
                if (hasLeft || hasRight) anyActiveRows++;
            }
        });

        // Both halves must carry significant text-bearing rows (handles both dense and sparse 2-column pages with a tall divider rule!)
        if (anyActiveRows < 40 || leftActiveRows < anyActiveRows * 0.32 || rightActiveRows < anyActiveRows * 0.32)
            return null;

        // Guard: Single-column colored verbal sheets (e.g., Ehab Crash Course with red stems & highlights)
        // often have wide horizontal option spacing that mimics a center gap — never split them into 2 columns!
        int redMiddleHits = 0;
        contentImg.ProcessPixelRows(accessor =>
        {
            int xStart = (int)(w * 0.36);
            int xEnd = (int)(w * 0.64);
            for (int y = (int)(h * 0.12); y < (int)(h * 0.88); y += 2)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = xStart; x <= xEnd; x += 2)
                {
                    var p = row[x];
                    if (p.R >= 115 && (p.R - p.G) >= 40 && (p.R - p.B) >= 40 && p.G < 145 && p.B < 145)
                        redMiddleHits++;
                }
            }
        });
        if (redMiddleHits >= 60)
            return null;

        int searchStart = (int)(w * 0.37);
        int searchEnd = (int)(w * 0.63);
        int lowInkThreshold = Math.Max(3, (int)(h * 0.018));
        int minGutterWidth = Math.Max(10, (int)(w * 0.014));

        int bestRunStart = -1;
        int bestRunLen = 0;
        int curStart = -1;
        int curLen = 0;
        int ruleAllowance = 0;

        for (int x = searchStart; x <= searchEnd; x++)
        {
            bool isLow = colInk[x] <= lowInkThreshold;
            // Allow up to 12px printed vertical divider line/rule inside a clean 2-column gutter
            if (!isLow && curLen >= 4 && ruleAllowance < 12)
            {
                ruleAllowance++;
                isLow = true;
            }
            else if (isLow)
            {
                ruleAllowance = 0;
            }

            if (isLow)
            {
                if (curStart < 0) curStart = x;
                curLen++;
                if (curLen > bestRunLen)
                {
                    bestRunLen = curLen;
                    bestRunStart = curStart;
                }
            }
            else
            {
                curStart = -1;
                curLen = 0;
                ruleAllowance = 0;
            }
        }

        if (bestRunLen >= minGutterWidth && bestRunStart >= 0)
        {
            return bestRunStart + bestRunLen / 2;
        }

        return null;
    }

    private static (string Path, int Width, int Height) SaveInferenceTile(
        Image<Rgba32> source,
        string outputPath,
        int maxLongestEdge,
        bool cleanFaintWatermarks)
    {
        int clampedMax = Math.Clamp(maxLongestEdge, 640, 1600);
        int longest = Math.Max(source.Width, source.Height);

        using var work = source.Clone();

        if (cleanFaintWatermarks)
        {
            CleanFaintWatermarksInPlace(work);
        }

        if (longest > clampedMax)
        {
            double scale = (double)clampedMax / longest;
            int targetW = Math.Max(1, (int)Math.Round(work.Width * scale));
            int targetH = Math.Max(1, (int)Math.Round(work.Height * scale));

            work.Mutate(ctx =>
            {
                ctx.Resize(new ResizeOptions
                {
                    Size = new Size(targetW, targetH),
                    Mode = ResizeMode.Stretch,
                    Sampler = KnownResamplers.Lanczos3
                });
                if (cleanFaintWatermarks)
                {
                    ctx.Contrast(1.08f);
                }
            });
        }
        else if (cleanFaintWatermarks)
        {
            work.Mutate(ctx => ctx.Contrast(1.06f));
        }

        work.SaveAsPng(outputPath);
        return (outputPath, work.Width, work.Height);
    }

    /// <summary>
    /// Gently suppresses ultra-faint anti-piracy pastel watermarks (light pink/mint ID stamps,
    /// pale gray copyright lines, pale blue open-book wash) on the inference tile ONLY,
    /// while leaving dark text, gold choice badges, and colored charts/tables completely intact.
    /// </summary>
    internal static void CleanFaintWatermarksInPlace(Image<Rgba32> img)
    {
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    ref Rgba32 p = ref row[x];
                    if (p.A < 20)
                    {
                        p = new Rgba32(255, 255, 255, 255);
                        continue;
                    }

                    int maxC = Math.Max(p.R, Math.Max(p.G, p.B));
                    int minC = Math.Min(p.R, Math.Min(p.G, p.B));
                    int sum = p.R + p.G + p.B;

                    // 1) Very light neutral gray wash / pale gray repeated copyright watermarks (>= 202)
                    //    (Preserves standard medium-gray chart slices around RGB 150-175!)
                    if (minC >= 202 && (maxC - minC) <= 18)
                    {
                        p = new Rgba32(255, 255, 255, 255);
                        continue;
                    }

                    // 2) Very pale pastel watermarks (light pink / light mint ID numbers, faint blue open-book)
                    //    (Preserves gold badges minC~140, yellow/orange/blue/green chart bars minC<120!)
                    if (minC >= 182 && maxC >= 230 && sum >= 618)
                    {
                        p = new Rgba32(255, 255, 255, 255);
                    }
                }
            }
        });
    }

    private static bool IsSignificantInkPixel(Rgba32 p)
    {
        if (p.A < 25) return false;
        // Ignore near-white pixels (> 240 in all channels)
        return p.R < 240 || p.G < 240 || p.B < 240;
    }
}
