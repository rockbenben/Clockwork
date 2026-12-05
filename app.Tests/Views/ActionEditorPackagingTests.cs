using System.Resources;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

public class ActionEditorPackagingTests
{
    [Fact]
    public void The_built_application_contains_the_canonical_editors_without_retired_window_resources()
    {
        var assembly = typeof(ReminderEditorWindow).Assembly;
        using var stream = assembly.GetManifestResourceStream("Clockwork.g.resources");
        Assert.NotNull(stream);
        using var reader = new ResourceReader(stream);
        var names = reader.Cast<System.Collections.DictionaryEntry>().Select(entry => Assert.IsType<string>(entry.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("views/remindereditorwindow.baml", names);
        Assert.Contains("views/actionprogramwindow.baml", names);
        Assert.Contains("views/actiongestureswindow.baml", names);
        foreach (var window in new[] { "StepEditorWindow", "GroupEditorWindow", "GestureManagerWindow" }) {
            Assert.DoesNotContain("views/" + window.ToLowerInvariant() + ".baml", names);
            Assert.Null(assembly.GetType("Clockwork.Views." + window));
        }
    }
}
