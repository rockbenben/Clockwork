using System.Drawing;
using Clockwork.Core;

namespace Clockwork.Views;

internal sealed record ActionSelectLayout(double MinWidth, double MinHeight, double MaxWidth, double MaxHeight, double Width, double Height, Point? ManualPosition)
{
    internal static ActionSelectLayout Build(ActionSelectRequest request, ActionSelectPlacement? previous, Rectangle work,
        double scaleX, double scaleY, double currentWidth, double currentHeight, bool restore = true)
    {
        if (work.Width <= 0 || work.Height <= 0 || !double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0) throw new ArgumentOutOfRangeException(nameof(work));
        double maxW = Math.Max(1, work.Width / scaleX - Math.Min(24, work.Width / scaleX / 4));
        double maxH = Math.Max(1, work.Height / scaleY - Math.Min(24, work.Height / scaleY / 4));
        double minW = Math.Min(280, maxW), minH = Math.Min(260, maxH), width = currentWidth, height = currentHeight;
        Point? manual = null;
        if (request.Location == "Manual")
        {
            var rect = ActionSelect.ManualBounds(request.MaxSize);
            manual = new(work.Left + (int)Math.Round(rect.Left * scaleX), work.Top + (int)Math.Round(rect.Top * scaleY));
            if (restore) { width = rect.Right - rect.Left; height = rect.Bottom - rect.Top; }
        }
        if (restore && previous != null)
        {
            if (ActionSelect.KeepsWidth(request.KeepPosition)) width = previous.Width;
            if (ActionSelect.KeepsHeight(request.KeepPosition)) height = previous.Height;
        }
        if (request.Location != "Manual" && request.MaxSize.Length > 0)
        {
            bool fixedSize = request.MaxSize.StartsWith('!'); var parts = (fixedSize ? request.MaxSize[1..] : request.MaxSize).Split(',');
            double Dimension(string value, double total, double scale) => value.TrimEnd().EndsWith('%') ? total * ActionSelect.Dimension(value) / 100 / scale : ActionSelect.Dimension(value);
            maxW = Math.Clamp(Dimension(parts[0], work.Width, scaleX), minW, maxW);
            maxH = Math.Clamp(Dimension(parts[1], work.Height, scaleY), minH, maxH);
            if (fixedSize) { width = minW = maxW; height = minH = maxH; }
        }
        return new(minW, minH, maxW, maxH, Math.Clamp(width, minW, maxW), Math.Clamp(height, minH, maxH), manual);
    }
    internal static Point Clamp(Point value, Rectangle work, int width, int height)
        => new(Math.Clamp(value.X, work.Left, Math.Max(work.Left, work.Right - width)), Math.Clamp(value.Y, work.Top, Math.Max(work.Top, work.Bottom - height)));
}
