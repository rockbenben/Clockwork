using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

internal static class ActionTextToolPicker
{
    internal static object FileDialog(string tool, string current)
    {
        string path = LocalSeed(current);
        string title = Strings.Get(ActionTextTools.Supported.Single(t => t.Key == tool).Label);
        if (tool == "SelectSingleFolder") return new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false, AddToRecent = false, InitialDirectory = path };
        Microsoft.Win32.FileDialog dialog = tool switch {
            "SelectSingleFile" or "SelectMultiFile" => new Microsoft.Win32.OpenFileDialog { Multiselect = tool == "SelectMultiFile", CheckFileExists = true },
            "SelectSavePath" => new Microsoft.Win32.SaveFileDialog { CreateTestFile = false, CreatePrompt = false, OverwritePrompt = false, CheckFileExists = false },
            _ => throw ActionModules.Invalid(tool)
        };
        dialog.Title = title; dialog.RestoreDirectory = true; dialog.AddToRecent = false; dialog.AddExtension = false;
        dialog.CheckPathExists = true; dialog.Filter = Strings.Get("Filter_Browse");
        if (path.Length > 0) { dialog.InitialDirectory = Path.GetDirectoryName(path) ?? ""; dialog.FileName = Path.GetFileName(path); }
        return dialog;
    }
    internal static string LocalSeed(string value)
    {
        if (value.Length > 32767 || value.IndexOfAny(['\r', '\n', '\0']) >= 0 || value.StartsWith(@"\\", StringComparison.Ordinal)) return "";
        try { return Path.IsPathFullyQualified(value) && (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.IsFile && !uri.IsUnc) ? Path.GetFullPath(value) : ""; }
        catch (ArgumentException) { return ""; }
    }
    internal static string? Read(ActionTextSelectRequest request, Func<bool> cancelled, Dispatcher dispatcher,
        Func<Window?, ActionTextToolSelection, Func<bool>, Func<IReadOnlyList<ActionSelectItem>>?, string?>? pick = null)
        => dispatcher.Invoke(() =>
    {
        if (cancelled()) throw new OperationCanceledException();
        if (pick == null && Win32.InTestHost) throw new InvalidOperationException("Text tools in tests require an explicit owned picker replacement.");
        Window? temporary = null;
        var owner = request.Owner as Window;
        bool file = request.Operation is "SelectSingleFile" or "SelectMultiFile" or "SelectSingleFolder" or "SelectSavePath";
        using var focus = owner == null && file ? ActionDialogFocus.Capture() : null;
        try
        {
            if (owner == null && file)
            {
                // A hidden handle gives cancellation an exact owner without adding an input window.
                temporary = new Window { Width = 1, Height = 1, ShowActivated = false, ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow, WindowStartupLocation = WindowStartupLocation.Manual };
                new WindowInteropHelper(temporary).EnsureHandle(); owner = temporary;
            }
            var result = (pick ?? Pick)(owner, new(request.Operation, request.CurrentValue, 0, 0), cancelled, request.SelectableActions);
            if (cancelled()) throw new OperationCanceledException();
            return result;
        }
        finally
        {
            if (temporary != null)
            {
                nint handle = new WindowInteropHelper(temporary).Handle;
                try { focus?.Restore(0, handle); } finally { temporary.Close(); }
            }
        }
    });
    internal static string? Pick(Window? owner, ActionTextToolSelection selection, Func<bool> cancelled,
        Func<IReadOnlyList<ActionSelectItem>>? selectableActions = null)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Text tools in tests require an explicit owned picker replacement.");
        if (cancelled()) throw new OperationCanceledException();
        if (selection.Tool == "EditInCodeWindow") return Edit(owner ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")), selection.Text, cancelled);
        if (selection.Tool is "SelectActionId" or "SelectActionName")
            return PickAction(owner,selection.Tool,(selectableActions??throw new InvalidOperationException(Strings.Get("Flow_ActionHostMissing")))(),cancelled);
        object dialog = FileDialog(selection.Tool, selection.Text);
        if (owner == null) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        using var close = new OwnedFileDialogCancellation(owner, cancelled);
        if (cancelled()) throw new OperationCanceledException();
        string? result = dialog switch {
            Microsoft.Win32.OpenFileDialog open => open.ShowDialog(owner) == true ? FileResult(open.FileNames) : null,
            Microsoft.Win32.SaveFileDialog save => save.ShowDialog(owner) == true ? save.FileName : null,
            Microsoft.Win32.OpenFolderDialog folder => folder.ShowDialog(owner) == true ? folder.FolderName : null,
            _ => throw ActionModules.Invalid(selection.Tool)
        };
        if (cancelled()) throw new OperationCanceledException(); return result;
    }
    internal static string FileResult(IReadOnlyList<string> files)
    {
        long size = 0;
        if (files.Count > 10000) throw ActionModules.Invalid("files");
        for (int i = 0; i < files.Count; i++) { size += files[i].Length + (i > 0 ? 2L : 0); if (size > 262144) throw ActionModules.Invalid("files"); }
        return string.Join("\r\n", files);
    }
    internal static string? PickAction(Window? owner,string tool,IReadOnlyList<ActionSelectItem> actions,Func<bool> cancelled,bool manageForeground=true)
    {
        var request=ActionRequest(tool,actions) with{Owner=owner};
        if(cancelled())throw new OperationCanceledException();
        var reply=ActionSelectWindow.Prompt(request,cancelled,owner,manageForeground);
        if(!reply.Accepted)return null;
        var item=actions[reply.Indices.Single()];return tool=="SelectActionId"?item.Value:item.Full;
    }
    internal static ActionSelectRequest ActionRequest(string tool,IReadOnlyList<ActionSelectItem> actions)
    {
        if(tool is not ("SelectActionId" or "SelectActionName"))throw ActionModules.Invalid(tool);
        return new("single",Strings.Get("Startup_Add"),"",actions,[],
            "CenterScreen","","0",0,false,false,"1","","NO_CONTROL",true,false,true,false,[],12,"",16,"");
    }
    internal static string? Edit(Window owner, string value, Func<bool> cancelled, bool manageForeground = true)
    {
        var culture = System.Globalization.CultureInfo.ReadOnly((System.Globalization.CultureInfo)System.Globalization.CultureInfo.CurrentCulture.Clone());
        var request = new ActionUserInputRequest("multiline", Strings.Get("Flow_Tool_EditInCodeWindow"), value, "", "", "", false, "CenterScreen", false, false,
            false, "Consolas", 14, "NO_CONTROL", "", false, Strings.Get("Flow_Tool_EditInCodeWindow"), culture);
        var reply = ActionUserInputWindow.Prompt(request, cancelled, owner, manageForeground);
        return reply.Accepted ? reply.Text : null;
    }
}
