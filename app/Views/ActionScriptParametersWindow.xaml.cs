using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;
using CheckBox = System.Windows.Controls.CheckBox;
using Control = System.Windows.Controls.Control;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

public partial class ActionScriptParametersWindow : Window
{
    private sealed record Option(string Title, string Value) { public override string ToString() => Title; }
    private readonly List<(ActionScriptParameter Parameter, Control Editor)> _editors = [];
    public IReadOnlyDictionary<string, object?>? Values { get; private set; }

    public ActionScriptParametersWindow(ActionScriptInputRequest request)
    {
        InitializeComponent(); WindowSizing.FitToWorkArea(this); DarkWindow.Apply(this);
        foreach (var parameter in request.Parameters.Where(p => p.Name != ActionModules.InputParameterName))
        {
            Fields.Children.Add(new TextBlock { Text = parameter.Title + (parameter.Required ? " *" : ""), Margin = new Thickness(0, 8, 0, 4) });
            Control editor;
            if (parameter.Options.Length > 0)
            {
                var choices = parameter.Options.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(line =>
                { int bar = line.IndexOf('|'); return new Option(line[..bar], line[(bar + 1)..]); }).ToArray();
                editor = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Option.Title), SelectedValuePath = nameof(Option.Value), SelectedValue = parameter.DefaultValue };
            }
            else if ((Nullable.GetUnderlyingType(parameter.Type) ?? parameter.Type) == typeof(bool))
                editor = new CheckBox { IsThreeState = parameter.Type == typeof(bool?), IsChecked = parameter.DefaultValue as bool? ?? (parameter.Type == typeof(bool) ? false : null) };
            else
            {
                bool multiline = parameter.MultiLine || parameter.Type.IsArray || parameter.Type == typeof(object);
                editor = new TextBox { Text = ActionScriptInputs.Format(parameter.DefaultValue), AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap,
                    MinHeight = multiline ? 60 : 0, MaxHeight = multiline ? 130 : double.PositiveInfinity,
                    VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
                    FlowDirection = parameter.Type == typeof(string) ? FlowDirection : System.Windows.FlowDirection.LeftToRight };
            }
            editor.Tag = parameter.Name;
            System.Windows.Automation.AutomationProperties.SetName(editor, parameter.Title);
            Fields.Children.Add(editor); _editors.Add((parameter, editor));
            if (parameter.Description.Length > 0) Fields.Children.Add(new TextBlock { Text = parameter.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,4,0,6) });
        }
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (parameter, editor) in _editors)
        {
            try
            {
                object? value = editor switch {
                    ComboBox options => options.SelectedValue,
                    CheckBox flag => flag.IsChecked,
                    TextBox text => ActionScriptInputs.Parse(parameter, text.Text), _ => null,
                };
                ActionScriptInputs.Validate(parameter, value); values.Add(parameter.Name, value);
            }
            catch (ActionScriptException error) { ErrorText.Text = error.Message; editor.BringIntoView(); editor.Focus(); return; }
        }
        Values = values; DialogResult = true;
    }

    public static IReadOnlyDictionary<string, object?>? Prompt(ActionScriptInputRequest request, Func<bool> cancelled, Window? owner = null)
    {
        if (cancelled()) return null;
        var window = new ActionScriptParametersWindow(request);
        owner ??= System.Windows.Application.Current?.Windows.Cast<Window>().LastOrDefault(w => w is not ActionScriptParametersWindow && w.IsActive && w.IsEnabled && w.WindowState != WindowState.Minimized);
        if (owner?.IsVisible == true) { window.Owner = owner; window.ShowInTaskbar = false; window.ShowActivated = owner.ShowActivated; }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        DialogForeground.Arm(window, cancelled);
        var timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        // Another modal invocation may temporarily disable this HWND; let that invocation unwind itself.
        timer.Tick += (_, _) => { if (cancelled() && Win32.IsWindowEnabled(new WindowInteropHelper(window).Handle)) { timer.Stop(); window.DialogResult = false; } };
        timer.Start();
        try { return window.ShowDialog() == true && !cancelled() ? window.Values : null; }
        finally { timer.Stop(); }
    }
}
