using System.Text;
using QiyasSimulator.Core.Interfaces;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace QiyasSimulator.Data.Seeding;

public sealed class SampleAssetGenerator
{
    private readonly IDataPathProvider _paths;

    public SampleAssetGenerator(IDataPathProvider paths)
    {
        _paths = paths;
    }

    public (string TrianglePath, string CirclePath, string ParallelPath, string CompositePath, string AudioCheckPath, string ListeningAudioPath) EnsureSeedAssets()
    {
        string triFull = Path.Combine(_paths.DiagramsDirectory, "seed_ar_triangle_30_60_90.png");
        string cirFull = Path.Combine(_paths.DiagramsDirectory, "seed_ar_circle_inscribed_square.png");
        string parFull = Path.Combine(_paths.DiagramsDirectory, "seed_ar_parallel_lines_angles.png");
        string cmpFull = Path.Combine(_paths.DiagramsDirectory, "seed_ar_composite_rectangle_triangle.png");
        string checkWavFull = Path.Combine(_paths.AudioDirectory, "audio_check_test.wav");
        string listenWavFull = Path.Combine(_paths.AudioDirectory, "listening_sample_01.wav");

        if (!File.Exists(triFull)) GenerateRightTriangle306090(triFull);
        if (!File.Exists(cirFull)) GenerateCircleInscribedSquare(cirFull);
        if (!File.Exists(parFull)) GenerateParallelLinesTransversal(parFull);
        if (!File.Exists(cmpFull)) GenerateCompositeRectangleTriangle(cmpFull);
        if (!File.Exists(checkWavFull)) GenerateChimeWav(checkWavFull, [523.25, 659.25, 783.99, 1046.50], 0.45);
        if (!File.Exists(listenWavFull)) GenerateListeningSampleWav(listenWavFull);

        return (
            _paths.MakeRelativeAssetPath(triFull),
            _paths.MakeRelativeAssetPath(cirFull),
            _paths.MakeRelativeAssetPath(parFull),
            _paths.MakeRelativeAssetPath(cmpFull),
            _paths.MakeRelativeAssetPath(checkWavFull),
            _paths.MakeRelativeAssetPath(listenWavFull));
    }

    private static void GenerateRightTriangle306090(string outputPath)
    {
        using var img = new Image<Rgba32>(420, 260, Color.White);
        var steelBlue = new Rgba32(76, 122, 166, 255);
        var lightFill = new Rgba32(236, 244, 251, 255);
        var darkNavy = new Rgba32(30, 65, 102, 255);
        var crimson = new Rgba32(204, 34, 34, 255);

        FillTriangle(img, 80, 50, 80, 210, 357, 210, lightFill);
        DrawLineThick(img, 80, 50, 80, 210, 3, steelBlue);
        DrawLineThick(img, 80, 210, 357, 210, 3, steelBlue);
        DrawLineThick(img, 80, 50, 357, 210, 3, steelBlue);

        // Right-angle square marker
        DrawLineThick(img, 80, 188, 102, 188, 2, darkNavy);
        DrawLineThick(img, 102, 188, 102, 210, 2, darkNavy);

        // 30° & 60° angle arcs
        DrawArc(img, 357, 210, 48, 180, 210, 2, crimson);
        DrawArc(img, 80, 50, 36, 30, 90, 2, darkNavy);

        // Eastern Arabic labels: ٣٠° , ٦٠° , ١٢ , س
        DrawArabicLabel(img, "٣٠°", 268, 184, 2, crimson);
        DrawArabicLabel(img, "٦٠°", 92, 92, 2, darkNavy);
        DrawArabicLabel(img, "١٢", 220, 98, 2, steelBlue);
        DrawArabicLabel(img, "س", 44, 124, 2, crimson);

        DrawBorder(img, new Rgba32(200, 220, 240, 255));
        img.SaveAsPng(outputPath);
    }

    private static void GenerateCircleInscribedSquare(string outputPath)
    {
        using var img = new Image<Rgba32>(360, 280, Color.White);
        int cx = 180, cy = 140, r = 104;
        var steelBlue = new Rgba32(76, 122, 166, 255);
        var shaded = new Rgba32(200, 220, 240, 255);
        var white = new Rgba32(255, 255, 255, 255);
        var crimson = new Rgba32(204, 34, 34, 255);

        FillCircle(img, cx, cy, r, shaded);
        int half = (int)Math.Round(r / Math.Sqrt(2));
        FillRect(img, cx - half, cy - half, half * 2, half * 2, white);

        DrawCircleOutline(img, cx, cy, r, 3, steelBlue);
        DrawRectOutline(img, cx - half, cy - half, half * 2, half * 2, 3, steelBlue);

        DrawLineThick(img, cx, cy, cx + half, cy - half, 2, crimson);
        FillCircle(img, cx, cy, 4, steelBlue);

        // Radius label in Eastern Arabic: ٦
        DrawArabicLabel(img, "٦", cx + 22, cy - 30, 2, crimson);
        DrawBorder(img, new Rgba32(200, 220, 240, 255));
        img.SaveAsPng(outputPath);
    }

    private static void GenerateParallelLinesTransversal(string outputPath)
    {
        using var img = new Image<Rgba32>(420, 260, Color.White);
        var steelBlue = new Rgba32(76, 122, 166, 255);
        var crimson = new Rgba32(204, 34, 34, 255);
        var darkNavy = new Rgba32(30, 65, 102, 255);

        DrawLineThick(img, 40, 85, 380, 85, 3, steelBlue);
        DrawLineThick(img, 40, 185, 380, 185, 3, steelBlue);

        // Parallel ticks
        DrawLineThick(img, 330, 77, 342, 85, 2, steelBlue);
        DrawLineThick(img, 330, 93, 342, 85, 2, steelBlue);
        DrawLineThick(img, 330, 177, 342, 185, 2, steelBlue);
        DrawLineThick(img, 330, 193, 342, 185, 2, steelBlue);

        // Transversal
        DrawLineThick(img, 120, 235, 295, 30, 3, darkNavy);

        DrawArc(img, 248, 85, 26, 0, 130, 2, crimson);
        DrawArc(img, 163, 185, 26, 310, 360, 2, steelBlue);

        // Eastern Arabic labels: ١١٥° , س
        DrawArabicLabel(img, "١١٥°", 188, 52, 2, crimson);
        DrawArabicLabel(img, "س", 198, 152, 2, steelBlue);

        DrawBorder(img, new Rgba32(200, 220, 240, 255));
        img.SaveAsPng(outputPath);
    }

    private static void GenerateCompositeRectangleTriangle(string outputPath)
    {
        using var img = new Image<Rgba32>(420, 260, Color.White);
        var steelBlue = new Rgba32(76, 122, 166, 255);
        var shaded = new Rgba32(200, 220, 240, 255);

        FillTriangle(img, 60, 205, 360, 205, 240, 55, shaded);
        DrawRectOutline(img, 60, 55, 300, 150, 3, steelBlue);
        DrawLineThick(img, 60, 205, 240, 55, 3, steelBlue);
        DrawLineThick(img, 360, 205, 240, 55, 3, steelBlue);

        // Eastern Arabic labels: ١٠ , ٦
        DrawArabicLabel(img, "١٠", 196, 218, 2, steelBlue);
        DrawArabicLabel(img, "٦", 34, 122, 2, steelBlue);

        DrawBorder(img, new Rgba32(200, 220, 240, 255));
        img.SaveAsPng(outputPath);
    }

    private static void GenerateChimeWav(string path, double[] frequencies, double noteDurationSec)
    {
        const int sampleRate = 44100;
        int samplesPerNote = (int)(sampleRate * noteDurationSec);
        int totalSamples = samplesPerNote * frequencies.Length;
        short[] buffer = new short[totalSamples];

        for (int n = 0; n < frequencies.Length; n++)
        {
            double freq = frequencies[n];
            int offset = n * samplesPerNote;
            for (int i = 0; i < samplesPerNote; i++)
            {
                double t = (double)i / sampleRate;
                double env = Math.Sin(Math.PI * i / samplesPerNote);
                double wave = 0.65 * Math.Sin(2 * Math.PI * freq * t)
                            + 0.25 * Math.Sin(2 * Math.PI * freq * 2 * t)
                            + 0.10 * Math.Sin(2 * Math.PI * freq * 3 * t);
                buffer[offset + i] = (short)(wave * env * 12000);
            }
        }

        WritePcm16MonoWav(path, buffer, sampleRate);
    }

    private static void GenerateListeningSampleWav(string path)
    {
        const int sampleRate = 44100;
        double[] notes = [440, 523.25, 0, 587.33, 659.25, 587.33, 0, 523.25, 659.25, 783.99, 0, 523.25, 440];
        double noteDur = 0.6;
        int samplesPerNote = (int)(sampleRate * noteDur);
        short[] buffer = new short[samplesPerNote * notes.Length];

        for (int n = 0; n < notes.Length; n++)
        {
            double freq = notes[n];
            if (freq <= 0) continue;
            int offset = n * samplesPerNote;
            for (int i = 0; i < samplesPerNote; i++)
            {
                double t = (double)i / sampleRate;
                double env = Math.Min(1.0, i / 1200.0) * Math.Min(1.0, (samplesPerNote - i) / 2000.0);
                double wave = 0.7 * Math.Sin(2 * Math.PI * freq * t) + 0.2 * Math.Sin(2 * Math.PI * freq * 1.5 * t);
                buffer[offset + i] = (short)(wave * env * 11000);
            }
        }

        WritePcm16MonoWav(path, buffer, sampleRate);
    }

    private static void WritePcm16MonoWav(string path, short[] samples, int sampleRate)
    {
        int byteRate = sampleRate * 2;
        int dataSize = samples.Length * 2;

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.ASCII);

        bw.Write("RIFF".ToCharArray());
        bw.Write(36 + dataSize);
        bw.Write("WAVE".ToCharArray());
        bw.Write("fmt ".ToCharArray());
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data".ToCharArray());
        bw.Write(dataSize);

        foreach (short s in samples)
            bw.Write(s);
    }

    // --- ImageSharp Primitives + Crisp Eastern Arabic Bitmap Glyphs ---

    private static void SetPixelSafe(Image<Rgba32> img, int x, int y, Rgba32 color)
    {
        if (x >= 0 && x < img.Width && y >= 0 && y < img.Height)
            img[x, y] = color;
    }

    private static void FillRect(Image<Rgba32> img, int x, int y, int w, int h, Rgba32 color)
    {
        for (int py = Math.Max(0, y); py < Math.Min(img.Height, y + h); py++)
            for (int px = Math.Max(0, x); px < Math.Min(img.Width, x + w); px++)
                img[px, py] = color;
    }

    private static void DrawRectOutline(Image<Rgba32> img, int x, int y, int w, int h, int thickness, Rgba32 color)
    {
        DrawLineThick(img, x, y, x + w, y, thickness, color);
        DrawLineThick(img, x + w, y, x + w, y + h, thickness, color);
        DrawLineThick(img, x + w, y + h, x, y + h, thickness, color);
        DrawLineThick(img, x, y + h, x, y, thickness, color);
    }

    private static void DrawBorder(Image<Rgba32> img, Rgba32 color) =>
        DrawRectOutline(img, 1, 1, img.Width - 3, img.Height - 3, 2, color);

    private static void DrawLineThick(Image<Rgba32> img, int x0, int y0, int x1, int y1, int thickness, Rgba32 color)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int r = Math.Max(0, thickness / 2);

        while (true)
        {
            for (int oy = -r; oy <= r; oy++)
                for (int ox = -r; ox <= r; ox++)
                    SetPixelSafe(img, x0 + ox, y0 + oy, color);

            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private static void FillCircle(Image<Rgba32> img, int cx, int cy, int r, Rgba32 color)
    {
        int r2 = r * r;
        for (int y = -r; y <= r; y++)
            for (int x = -r; x <= r; x++)
                if (x * x + y * y <= r2)
                    SetPixelSafe(img, cx + x, cy + y, color);
    }

    private static void DrawCircleOutline(Image<Rgba32> img, int cx, int cy, int r, int thickness, Rgba32 color)
    {
        int steps = Math.Max(360, r * 6);
        for (int i = 0; i < steps; i++)
        {
            double angle = 2 * Math.PI * i / steps;
            int x = cx + (int)Math.Round(r * Math.Cos(angle));
            int y = cy + (int)Math.Round(r * Math.Sin(angle));
            FillCircle(img, x, y, Math.Max(1, thickness / 2), color);
        }
    }

    private static void DrawArc(Image<Rgba32> img, int cx, int cy, int r, double startDeg, double endDeg, int thickness, Rgba32 color)
    {
        int steps = Math.Max(60, (int)(Math.Abs(endDeg - startDeg) * 2));
        for (int i = 0; i <= steps; i++)
        {
            double deg = startDeg + (endDeg - startDeg) * i / steps;
            double rad = deg * Math.PI / 180.0;
            int x = cx + (int)Math.Round(r * Math.Cos(rad));
            int y = cy + (int)Math.Round(r * Math.Sin(rad));
            FillCircle(img, x, y, Math.Max(1, thickness / 2), color);
        }
    }

    private static void FillTriangle(Image<Rgba32> img, int x1, int y1, int x2, int y2, int x3, int y3, Rgba32 color)
    {
        int minX = Math.Max(0, Math.Min(x1, Math.Min(x2, x3)));
        int maxX = Math.Min(img.Width - 1, Math.Max(x1, Math.Max(x2, x3)));
        int minY = Math.Max(0, Math.Min(y1, Math.Min(y2, y3)));
        int maxY = Math.Min(img.Height - 1, Math.Max(y1, Math.Max(y2, y3)));

        static float Edge(int ax, int ay, int bx, int by, int px, int py) =>
            (px - ax) * (by - ay) - (py - ay) * (bx - ax);

        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                float e1 = Edge(x1, y1, x2, y2, px, py);
                float e2 = Edge(x2, y2, x3, y3, px, py);
                float e3 = Edge(x3, y3, x1, y1, px, py);
                bool hasNeg = (e1 < 0) || (e2 < 0) || (e3 < 0);
                bool hasPos = (e1 > 0) || (e2 > 0) || (e3 > 0);
                if (!(hasNeg && hasPos))
                    img[px, py] = color;
            }
        }
    }

    // Crisp 7x9 pixel glyphs for Eastern Arabic numerals (٠-٩), °, and Arabic variable س
    private static readonly Dictionary<char, string[]> ArabicGlyphs = new()
    {
        ['٠'] = ["00000", "00000", "00100", "01110", "00100", "00000", "00000"],
        ['١'] = ["00100", "00100", "00100", "00100", "00100", "00100", "00100"],
        ['٢'] = ["01001", "01001", "01110", "01000", "01000", "01000", "01000"],
        ['٣'] = ["10101", "10101", "11111", "10000", "10000", "10000", "10000"],
        ['٥'] = ["00100", "01010", "10001", "10001", "10001", "01010", "00100"],
        ['٦'] = ["11110", "00010", "00010", "00010", "00010", "00010", "00010"],
        ['°'] = ["01100", "10010", "01100", "00000", "00000", "00000", "00000"],
        ['س'] = ["00010101", "00010101", "10011111", "10001000", "10001000", "01110000", "00000000"]
    };

    private static void DrawArabicLabel(Image<Rgba32> img, string text, int x, int y, int scale, Rgba32 color)
    {
        int cursorX = x;
        foreach (char c in text)
        {
            if (ArabicGlyphs.TryGetValue(c, out var rows))
            {
                int glyphW = rows[0].Length;
                for (int r = 0; r < rows.Length; r++)
                    for (int col = 0; col < glyphW; col++)
                        if (rows[r][col] == '1')
                            FillRect(img, cursorX + col * scale, y + r * scale, scale, scale, color);
                cursorX += (glyphW + 2) * scale;
            }
            else
            {
                cursorX += 5 * scale;
            }
        }
    }
}
