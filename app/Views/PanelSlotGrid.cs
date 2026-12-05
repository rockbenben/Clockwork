using System.Windows;
using System.Windows.Media;
using Clockwork.Core;
using Brush = System.Windows.Media.Brush;
using Panel = System.Windows.Controls.Panel;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace Clockwork.Views;

public sealed class PanelSlotGrid : Panel
{
    public static readonly DependencyProperty SlotProperty = DependencyProperty.RegisterAttached("Slot", typeof(int),
        typeof(PanelSlotGrid), new FrameworkPropertyMetadata(0,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static int GetSlot(DependencyObject element) => (int)element.GetValue(SlotProperty);
    public static void SetSlot(DependencyObject element, int value) => element.SetValue(SlotProperty, value);

    public static readonly DependencyProperty ColumnsProperty = Register(nameof(Columns), 4);
    public static readonly DependencyProperty CellWidthProperty = Register(nameof(CellWidth),
        PanelMetrics.For(null).Width + PanelMetrics.TileGap * 2);
    public static readonly DependencyProperty CellHeightProperty = Register(nameof(CellHeight), PanelMetrics.RowHeight(null, false));

    public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    public double CellWidth { get => (double)GetValue(CellWidthProperty); set => SetValue(CellWidthProperty, value); }
    public double CellHeight { get => (double)GetValue(CellHeightProperty); set => SetValue(CellHeightProperty, value); }

    private static DependencyProperty Register(string name, object value)
        => DependencyProperty.Register(name, value.GetType(), typeof(PanelSlotGrid),
            new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private int? _highlight;

    internal void Highlight(int? slot)
    {
        if (_highlight == slot) return;
        _highlight = slot;
        InvalidateVisual();
    }

    internal int? SlotAt(Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= Math.Min(ActualWidth, Columns * CellWidth)
            || point.Y >= ActualHeight) return null;
        return (int)(point.Y / CellHeight) * Columns + (int)(point.X / CellWidth);
    }

    internal static int RowsFor(int extent, int columns) => (extent + columns - 1) / columns;
    internal int Extent => Children.Cast<UIElement>().Select(GetSlot).DefaultIfEmpty(-1).Max() + 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var cell = new Size(CellWidth, CellHeight);
        int extent = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(cell);
            extent = Math.Max(extent, GetSlot(child) + 1);
        }
        return new Size(Columns * CellWidth, RowsFor(extent, Columns) * CellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in InternalChildren)
            child.Arrange(Cell(GetSlot(child)));
        return finalSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (_highlight is int slot && TryFindResource("BrushAccent") is Brush accent)
        {
            var rect = Cell(slot);
            rect.Inflate(-0.75, -0.75);
            drawingContext.DrawRoundedRectangle(null, new Pen(accent, 1.5), rect, 5, 5);
        }
    }

    private Rect Cell(int slot) => new(slot % Columns * CellWidth, slot / Columns * CellHeight, CellWidth, CellHeight);
}
