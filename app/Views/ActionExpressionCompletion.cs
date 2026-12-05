using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Border = System.Windows.Controls.Border;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using Control = System.Windows.Controls.Control;
using Binding = System.Windows.Data.Binding;

namespace Clockwork.Views;

internal sealed class ActionExpressionCompletion
{
    private static readonly ConditionalWeakTable<TextBox, ActionExpressionCompletion> Attached = new();
    private static readonly RoutedCommand CompleteCommand = new();
    private readonly TextBox _field;
    private Func<IEnumerable<ActionVariable>> _variables;
    private ActionScriptLanguage.Completion? _completion;
    private (string Name, ActionValueType Type, string CSharpType)[] _declarations = [];
    private string _text = "";
    private int _caret;
    private bool _refresh;
    private Window? _owner;
    internal ListBox Items { get; } = new() { DisplayMemberPath = "Name", Focusable = false, MaxHeight = 176, MinWidth = 200,
        BorderThickness = new Thickness(0), FlowDirection = System.Windows.FlowDirection.LeftToRight };
    internal Popup Popup { get; } = new() { Placement = PlacementMode.Bottom, StaysOpen = true, AllowsTransparency = true, Focusable = false };

    internal static ActionExpressionCompletion Attach(TextBox field, Func<IEnumerable<ActionVariable>> variables)
    {
        var assistance = Attached.GetValue(field, key => new(key, variables));
        assistance._variables = variables; assistance.Close(); return assistance;
    }
    private ActionExpressionCompletion(TextBox field, Func<IEnumerable<ActionVariable>> variables)
    {
        _field = field; _variables = variables;
        var frame = new Border { Child = Items, BorderThickness = new Thickness(1), Padding = new Thickness(3), MaxHeight = 184 };
        frame.SetResourceReference(Border.BackgroundProperty, "BrushSlate"); frame.SetResourceReference(Border.BorderBrushProperty, "BrushLine");
        Items.SetResourceReference(Control.BackgroundProperty, "BrushSlate"); Items.SetResourceReference(Control.ForegroundProperty, "BrushPaper");
        var style = new Style(typeof(ListBoxItem), field.TryFindResource(typeof(ListBoxItem)) as Style);
        style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("Description"))); Items.ItemContainerStyle = style;
        Popup.Child = frame; Popup.PlacementTarget = field;
        field.ToolTip = (field.ToolTip is string previous ? previous + "\n" : "") + Strings.Get("Flow_ExpressionCompletionHint");
        field.InputBindings.Add(new KeyBinding(CompleteCommand, Key.Space, ModifierKeys.Control));
        field.CommandBindings.Add(new CommandBinding(CompleteCommand, (_, e) => { Show(); e.Handled = true; },
            (_, e) => { e.CanExecute = CanEdit; e.Handled = true; }));
        field.PreviewTextInput += (_, _) => _refresh = Popup.IsOpen;
        field.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler((_, e) => {
            bool refresh = _refresh; _refresh = false;
            if (refresh || e.Text is "{" or ".") Show();
        }), true);
        field.TextChanged += (_, _) => Close(); field.SelectionChanged += (_, _) => Close();
        field.PreviewKeyDown += KeyDown;
        field.LostKeyboardFocus += (_, _) => Close(); field.IsEnabledChanged += (_, _) => { if (!CanEdit) Close(); };
        field.Loaded += (_, _) => BindOwner(); field.Unloaded += (_, _) => { Close(); UnbindOwner(); };
        Items.PreviewMouseLeftButtonDown += (_, e) => {
            if (ItemsControl.ContainerFromElement(Items, e.OriginalSource as DependencyObject) is ListBoxItem item)
            { Items.SelectedItem = item.DataContext; Accept(); e.Handled = true; }
        };
        if (field.IsLoaded) BindOwner();
    }
    private bool CanEdit => _field.IsEnabled && !_field.IsReadOnly;
    private (string Name, ActionValueType Type, string CSharpType)[] Declarations()
        => _variables().Select(variable => (variable.Name, variable.Type, variable.CSharpType)).ToArray();
    internal void Show()
    {
        Close();
        if (!CanEdit || !_field.IsVisible) return;
        _text = _field.Text; _caret = _field.CaretIndex; _declarations = Declarations();
        _completion = ActionExpression.Complete(_text, _caret, _declarations.Select(variable => new ActionVariable { Name = variable.Name, Type = variable.Type, CSharpType = variable.CSharpType }));
        if (_completion.Items.Length == 0) { Close(); return; }
        Items.ItemsSource = _completion.Items; Items.SelectedIndex = 0;
        ((FrameworkElement)Popup.Child).Width = Math.Clamp(_field.ActualWidth, 220, 520);
        Popup.IsOpen = true;
    }
    internal void Accept()
    {
        if (!CanEdit || _completion == null || Items.SelectedItem is not ActionScriptLanguage.Item item
            || _field.Text != _text || _field.CaretIndex != _caret || !Declarations().SequenceEqual(_declarations)) { Close(); return; }
        var span = _completion; Close();
        _field.BeginChange();
        try { _field.Select(span.Start, span.Length); _field.SelectedText = item.Text; _field.Select(span.Start + item.Text.Length, 0); }
        finally { _field.EndChange(); }
    }
    private void KeyDown(object sender, KeyEventArgs e)
    {
        if (!Popup.IsOpen || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key is Key.Enter or Key.Tab || e.Key == Key.Space && Items.SelectedItem is ActionScriptLanguage.Item { Text: var text } && text.StartsWith('{'))
        { Accept(); e.Handled = true; }
        else if (e.Key is Key.Up or Key.Down)
        { Items.SelectedIndex = Math.Clamp(Items.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, Items.Items.Count - 1); Items.ScrollIntoView(Items.SelectedItem); e.Handled = true; }
        else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
    internal void Close() { Popup.IsOpen = false; Items.ItemsSource = null; _completion = null; }
    private void BindOwner()
    {
        UnbindOwner(); _owner = Window.GetWindow(_field);
        if (_owner != null) { _owner.Deactivated += OwnerClosed; _owner.Closed += OwnerClosed; }
    }
    private void UnbindOwner()
    { if (_owner != null) { _owner.Deactivated -= OwnerClosed; _owner.Closed -= OwnerClosed; _owner = null; } }
    private void OwnerClosed(object? sender, EventArgs e) => Close();
}
