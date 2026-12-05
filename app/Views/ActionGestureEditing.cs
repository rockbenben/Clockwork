using System.Windows;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

internal static class ActionGestureEditing
{
    internal static bool Edit(Window? owner, ActionLibrary library, GestureEditorHost? host = null)
    {
        var saved = library.ObserverSnapshot;
        var editor = new ActionGesturesWindow(saved, host, document => library.Save(document, saved)) { Owner = owner };
        // Match the existing tray-manager policy when the main window is hidden.
        if (owner == null) { editor.WindowStartupLocation = WindowStartupLocation.CenterScreen; editor.Topmost = true; }
        return editor.ShowDialog() == true;
    }
}
