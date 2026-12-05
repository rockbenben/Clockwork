using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Binding = System.Windows.Data.Binding;

namespace Clockwork.Views;

public partial class ActionStepParametersWindow : Window
{
    internal static Action<ActionStepParametersWindow>? Rehearse;
    internal ActionStepParametersWindow(FrameworkElement body, ActionProgramWindow editor)
    {
        InitializeComponent(); Native.DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        SourceInitialized += (_, _) => BodyHost.MaxHeight = Math.Max(80, Math.Min(600, MaxHeight - 180));
        SizeChanged += (_, _) => BodyHost.MaxHeight = Math.Max(80, Math.Min(600, MaxHeight - 180));
        BodyHost.Content = body;
        AdvancedToggle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(ActionProgramWindow.AdvancedParameters)) { Source = editor, Mode = BindingMode.TwoWay });
        if (Rehearse != null) { ShowActivated = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = Top = -10000; }
        Loaded += (_, _) => { if (Rehearse != null) Dispatcher.BeginInvoke(() => Rehearse?.Invoke(this), DispatcherPriority.ApplicationIdle); };
    }
    internal void ReleaseBody() => BodyHost.Content = null;
    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
