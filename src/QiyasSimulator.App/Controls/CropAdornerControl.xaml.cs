using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;

namespace QiyasSimulator.App.Controls;

public partial class CropAdornerControl : UserControl
{
    public static readonly DependencyProperty ImagePathProperty = DependencyProperty.Register(
        nameof(ImagePath), typeof(string), typeof(CropAdornerControl),
        new PropertyMetadata(string.Empty, OnImagePathChanged));

    public static readonly DependencyProperty ShowCropBoxProperty = DependencyProperty.Register(
        nameof(ShowCropBox), typeof(bool), typeof(CropAdornerControl),
        new PropertyMetadata(false, OnBoxChanged));

    public static readonly DependencyProperty BboxYMinProperty = DependencyProperty.Register(
        nameof(BboxYMin), typeof(int), typeof(CropAdornerControl),
        new FrameworkPropertyMetadata(150, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoxChanged));

    public static readonly DependencyProperty BboxXMinProperty = DependencyProperty.Register(
        nameof(BboxXMin), typeof(int), typeof(CropAdornerControl),
        new FrameworkPropertyMetadata(150, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoxChanged));

    public static readonly DependencyProperty BboxYMaxProperty = DependencyProperty.Register(
        nameof(BboxYMax), typeof(int), typeof(CropAdornerControl),
        new FrameworkPropertyMetadata(500, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoxChanged));

    public static readonly DependencyProperty BboxXMaxProperty = DependencyProperty.Register(
        nameof(BboxXMax), typeof(int), typeof(CropAdornerControl),
        new FrameworkPropertyMetadata(850, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoxChanged));

    public event EventHandler? CropCommitted;

    public CropAdornerControl()
    {
        InitializeComponent();
    }

    public string ImagePath
    {
        get => (string)GetValue(ImagePathProperty);
        set => SetValue(ImagePathProperty, value);
    }

    public bool ShowCropBox
    {
        get => (bool)GetValue(ShowCropBoxProperty);
        set => SetValue(ShowCropBoxProperty, value);
    }

    public int BboxYMin
    {
        get => (int)GetValue(BboxYMinProperty);
        set => SetValue(BboxYMinProperty, value);
    }

    public int BboxXMin
    {
        get => (int)GetValue(BboxXMinProperty);
        set => SetValue(BboxXMinProperty, value);
    }

    public int BboxYMax
    {
        get => (int)GetValue(BboxYMaxProperty);
        set => SetValue(BboxYMaxProperty, value);
    }

    public int BboxXMax
    {
        get => (int)GetValue(BboxXMaxProperty);
        set => SetValue(BboxXMaxProperty, value);
    }

    private static void OnImagePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CropAdornerControl ctrl)
            ctrl.LoadSourceImage();
    }

    private static void OnBoxChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CropAdornerControl ctrl)
            ctrl.SyncVisualRectangle();
    }

    private void LoadSourceImage()
    {
        if (string.IsNullOrWhiteSpace(ImagePath) || !File.Exists(ImagePath))
        {
            SourceImage.Source = null;
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(ImagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            SourceImage.Source = bmp;
            ImageLayer.Width = bmp.PixelWidth;
            ImageLayer.Height = bmp.PixelHeight;
            OverlayCanvas.Width = bmp.PixelWidth;
            OverlayCanvas.Height = bmp.PixelHeight;
            SyncVisualRectangle();
        }
        catch
        {
            SourceImage.Source = null;
        }
    }

    private void OnImageLayerSizeChanged(object sender, SizeChangedEventArgs e) => SyncVisualRectangle();

    private void SyncVisualRectangle()
    {
        double w = OverlayCanvas.Width;
        double h = OverlayCanvas.Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0)
            return;

        int x1 = Math.Clamp(Math.Min(BboxXMin, BboxXMax), 0, 1000);
        int x2 = Math.Clamp(Math.Max(BboxXMin, BboxXMax), 0, 1000);
        int y1 = Math.Clamp(Math.Min(BboxYMin, BboxYMax), 0, 1000);
        int y2 = Math.Clamp(Math.Max(BboxYMin, BboxYMax), 0, 1000);

        double left = x1 / 1000.0 * w;
        double top = y1 / 1000.0 * h;
        double rectW = Math.Max(24, (x2 - x1) / 1000.0 * w);
        double rectH = Math.Max(24, (y2 - y1) / 1000.0 * h);

        Canvas.SetLeft(CropBorder, left);
        Canvas.SetTop(CropBorder, top);
        CropBorder.Width = rectW;
        CropBorder.Height = rectH;
    }

    private (int dxNorm, int dyNorm) ToNormalizedDelta(DragDeltaEventArgs e)
    {
        double w = OverlayCanvas.Width;
        double h = OverlayCanvas.Height;
        if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0)
            return (0, 0);

        int dx = (int)Math.Round(e.HorizontalChange / w * 1000.0);
        int dy = (int)Math.Round(e.VerticalChange / h * 1000.0);
        return (dx, dy);
    }

    private void OnMoveDelta(object sender, DragDeltaEventArgs e)
    {
        var (dx, dy) = ToNormalizedDelta(e);
        int width = BboxXMax - BboxXMin;
        int height = BboxYMax - BboxYMin;

        int newX1 = Math.Clamp(BboxXMin + dx, 0, 1000 - width);
        int newY1 = Math.Clamp(BboxYMin + dy, 0, 1000 - height);

        BboxXMin = newX1;
        BboxXMax = newX1 + width;
        BboxYMin = newY1;
        BboxYMax = newY1 + height;
    }

    private void OnTopLeftDelta(object sender, DragDeltaEventArgs e)
    {
        var (dx, dy) = ToNormalizedDelta(e);
        BboxXMin = Math.Clamp(BboxXMin + dx, 0, BboxXMax - 20);
        BboxYMin = Math.Clamp(BboxYMin + dy, 0, BboxYMax - 20);
    }

    private void OnTopRightDelta(object sender, DragDeltaEventArgs e)
    {
        var (dx, dy) = ToNormalizedDelta(e);
        BboxXMax = Math.Clamp(BboxXMax + dx, BboxXMin + 20, 1000);
        BboxYMin = Math.Clamp(BboxYMin + dy, 0, BboxYMax - 20);
    }

    private void OnBottomLeftDelta(object sender, DragDeltaEventArgs e)
    {
        var (dx, dy) = ToNormalizedDelta(e);
        BboxXMin = Math.Clamp(BboxXMin + dx, 0, BboxXMax - 20);
        BboxYMax = Math.Clamp(BboxYMax + dy, BboxYMin + 20, 1000);
    }

    private void OnBottomRightDelta(object sender, DragDeltaEventArgs e)
    {
        var (dx, dy) = ToNormalizedDelta(e);
        BboxXMax = Math.Clamp(BboxXMax + dx, BboxXMin + 20, 1000);
        BboxYMax = Math.Clamp(BboxYMax + dy, BboxYMin + 20, 1000);
    }

    private void OnAnyDragCompleted(object sender, DragCompletedEventArgs e)
    {
        CropCommitted?.Invoke(this, EventArgs.Empty);
    }
}
