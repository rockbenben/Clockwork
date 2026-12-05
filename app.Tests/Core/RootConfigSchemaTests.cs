using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class RootConfigSchemaTests
{
    [Fact]
    public void First_run_contains_only_disabled_reminders_settings_and_sites()
    {
        var config = RootConfig.Default();
        Assert.Equal(4, config.Reminders.Count); Assert.All(config.Reminders, reminder => { Assert.False(reminder.Enabled); Assert.Null(reminder.LibraryAction); Assert.True(reminder.Sound); });
        Assert.Contains(config.Reminders, reminder => reminder.RecurType == "monthly"); Assert.Empty(config.Sites);
        Assert.False(config.Settings.GesturesEnabled); Assert.Equal("FixedBottomCenter", config.Settings.ActionNotifyPlacement);
        Assert.False(ConfigStore.Normalize(config));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(config, ConfigStore.JsonOptions));
        Assert.Equal(new[] { "reminders", "settings", "sites" }, json.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
        Assert.DoesNotContain("panelSchema", json.RootElement.GetRawText());
    }

    [Theory]
    [InlineData("templates")]
    [InlineData("launchItems")]
    [InlineData("specialSteps")]
    public void Retired_root_fields_are_rejected_even_when_empty_and_reading_preserves_the_original(string field)
    {
        var text = "{\"" + field + "\":[],\"reminders\":[{\"message\":\"keep\"}]}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RootConfig>(text, ConfigStore.JsonOptions));
        var path = Path.Combine(Path.GetTempPath(), "cw-retired-root-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, text);
            _ = ConfigStore.Read(path, out var normalized, out var unreadable);
            Assert.True(unreadable); Assert.False(normalized); Assert.Equal(text, File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Retired_panel_version_is_rejected_without_changing_ordinary_missing_setting_defaults()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RootConfig>("{\"settings\":{\"panelSchema\":5}}", ConfigStore.JsonOptions));
        var config = JsonSerializer.Deserialize<RootConfig>("{\"settings\":{}}", ConfigStore.JsonOptions)!;
        Assert.Empty(config.Reminders); Assert.True(config.Settings.GesturesEnabled); Assert.Equal("", config.Settings.ActionNotifyPlacement);
        Assert.False(ConfigStore.Normalize(config));
    }

    [Fact]
    public void Reminder_identities_are_unique_across_fresh_configuration_instances()
    {
        var first = RootConfig.Default(); var second = RootConfig.Default();
        Assert.Equal(first.Reminders.Count, first.Reminders.Select(reminder => reminder.Id).Distinct().Count());
        Assert.Empty(first.Reminders.Select(reminder => reminder.Id).Intersect(second.Reminders.Select(reminder => reminder.Id)));
    }
}
