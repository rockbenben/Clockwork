using Clockwork.Core;
using ICSharpCode.AvalonEdit.Folding;

namespace Clockwork.Views;

public partial class ActionScriptWindow
{
    private FoldingManager _folding = null!;

    private void InitializeFolding()
    {
        _folding = FoldingManager.Install(SourceBox.TextArea);
        var marker = (System.Windows.Media.Brush)FindResource("BrushMuted");
        var background = (System.Windows.Media.Brush)FindResource("BrushInk");
        void UpdateBrushes(object? sender, EventArgs e)
        {
            // AvalonEdit freezes its marker pens; theme brushes contain live resource expressions.
            FoldingMargin.SetFoldingMarkerBrush(SourceBox, marker.CloneCurrentValue());
            FoldingMargin.SetFoldingMarkerBackgroundBrush(SourceBox, background.CloneCurrentValue());
        }
        marker.Changed += UpdateBrushes; background.Changed += UpdateBrushes; UpdateBrushes(null, EventArgs.Empty);
        SourceBox.TextArea.SelectionBrush = (System.Windows.Media.Brush)FindResource("BrushAccent");
        SourceBox.TextArea.SelectionForeground = (System.Windows.Media.Brush)FindResource("BrushInk");
        SourceBox.TextChanged += SourceForFoldingChanged;
        Closed += (_, _) => {
            marker.Changed -= UpdateBrushes; background.Changed -= UpdateBrushes;
            SourceBox.TextChanged -= SourceForFoldingChanged; FoldingManager.Uninstall(_folding);
        };
        RefreshFolding();
    }

    private void SourceForFoldingChanged(object? sender, EventArgs e) => RefreshFolding();

    private void RefreshFolding() => _folding.UpdateFoldings(
        ActionSourceFolding.Find(SourceBox.Text).Select(region => new NewFolding(region.Start, region.End) { Name = "{ … }" }), -1);

    private void RevealSource(int start, int length)
    {
        foreach (var fold in _folding.AllFoldings)
            if (fold.StartOffset < start + Math.Max(1, length) && fold.EndOffset > start) fold.IsFolded = false;
        SourceBox.Select(start, length);
    }
}
