using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

internal static class ActionCreationMenu
{
    internal static void Fill(ItemsControl menu, Action<ActionDefinition> create, ActionLibraryDocument? catalog = null, bool includeTemplates = true)
    {
        void Add(string label, ActionContent content, string? name = null)
        {
            var item = new MenuItem { Header = Strings.Get(label), Icon = Icon(content) };
            item.Click += (_, _) => create(new() { Name = Strings.Get(name ?? label), Content = content });
            menu.Items.Add(item);
        }
        object Icon(ActionContent content) => IconVisual.Make(PanelIcon.Resolve(null, ActionLaunch.Kind(content)), 18,
            (System.Windows.Media.Brush)menu.FindResource("BrushPaper"));

        if (catalog != null) Add("Flow_Title", new ActionProgram(), "Builder_New");
        Add("Ed_Url", new UrlOperation());
        Add("Kind_app", new StartProgramOperation());
        Add("Action_OpenFile", new OpenFileOperation());
        Add("Action_OpenFolder", new OpenFolderOperation());
        foreach (var (kind, label) in BasicOperation.Types) Add(label, BasicOperation.Create(kind)!);
        menu.Items.Add(new Separator());
        Add("Script_New", new ScriptOperation { Source = ActionScriptWindow.InitialSource }, "Script_Title");
        Add("Flow_AddSearch", ActionModules.SearchSelection());
        if (catalog != null && includeTemplates) AddCalls(menu, catalog, create);
    }

    internal static void AddCalls(ItemsControl menu, ActionLibraryDocument catalog, Action<ActionDefinition> create)
    {
        menu.Items.Add(BuiltinMenu(create));
        var templates = new MenuItem { Header = Strings.Get("Tpl_Use") };
        FillTemplates(templates, catalog, create);
        menu.Items.Add(templates);
    }

    internal static void FillTemplates(ItemsControl menu, ActionLibraryDocument catalog, Action<ActionDefinition> create)
    {
        foreach (var template in ActionTemplates.Presets(catalog))
        {
            var definition = template.Definition;
            var item = new MenuItem { Header = definition.Name, Icon = IconVisual.Make(PanelIcon.Resolve(definition), 18,
                (System.Windows.Media.Brush)menu.FindResource("BrushPaper")) };
            item.Click += (_, _) => create(ActionTemplateCall.Create(template));
            menu.Items.Add(item);
        }
    }

    internal static MenuItem BuiltinMenu(Action<ActionDefinition> create)
    {
        var builtins = new MenuItem { Header = Strings.Get("Builtin_Invoke") };
        FillBuiltins(builtins, create);
        return builtins;
    }

    internal static void FillBuiltins(ItemsControl menu, Action<ActionDefinition> create)
    {
        foreach (var key in BuiltinActions.Keys)
        {
            var definition = BuiltinActions.Definition(key);
            var item = new MenuItem { Header = definition.Name };
            item.Click += (_, _) => create(new() { Name = definition.Name, Content = new BuiltinActionCall { Key = key, LiteralLaunchFields = key == "launch" } });
            menu.Items.Add(item);
        }
    }
}
