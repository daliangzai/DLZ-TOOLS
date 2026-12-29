using System.Windows;
using System.Windows.Media;

namespace DlzTools.Modules.AudioMonitor;

/// <summary>分段式响度条：按 0..1 的值点亮若干小段，颜色由绿到黄再到红。</summary>
public sealed class LevelBar : FrameworkElement
{
    public const int Segments = 14;

    private const double SegmentHeight = 12;
    private const double SegmentGap = 2;
    private const double MaxBarWidth = 160;
    private const double DefaultBarWidth = 96;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LevelBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    private static readonly Brush LitLow = Frozen("#22C55E");
    private static readonly Brush LitMid = Frozen("#F59E0B");
    private static readonly Brush LitHigh = Frozen("#EF4444");
    private static readonly Brush Dim = Frozen("#26324A");

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? DefaultBarWidth : Math.Min(availableSize.Width, MaxBarWidth);
        return new Size(width, SegmentHeight);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        double width = ActualWidth;
        double height = Math.Min(ActualHeight, SegmentHeight);
        if (width < 8 || height <= 0) return;

        double segmentWidth = (width - SegmentGap * (Segments - 1)) / Segments;
        if (segmentWidth < 1) return;

        double value = Math.Clamp(Value, 0.0, 1.0);
        int lit = (int)Math.Ceiling(value * Segments - 0.0001);
        double top = (ActualHeight - height) / 2.0;

        // 前 9 格绿色；第 10–11 格黄色（约 -14 dBFS 起）；第 12–14 格红色（约 -3.4 dBFS 起，接近满刻度）
        for (int i = 0; i < Segments; i++)
        {
            Brush brush = i >= lit ? Dim : i < 9 ? LitLow : i < 11 ? LitMid : LitHigh;
            var rect = new Rect(i * (segmentWidth + SegmentGap), top, segmentWidth, height);
            drawingContext.DrawRoundedRectangle(brush, null, rect, 1.6, 1.6);
        }
    }

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
