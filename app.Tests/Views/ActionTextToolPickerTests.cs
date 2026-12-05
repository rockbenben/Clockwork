using System.IO;
using System.Windows;
using Clockwork.Core;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTextToolPickerTests(WpfHost host)
{
    [Theory] [InlineData("SelectSingleFile", false)] [InlineData("SelectMultiFile", true)]
    public void File_picker_configuration_preserves_CWD_requires_existing_files_and_adds_no_recent_item(string tool, bool multiple) => host.Invoke(() =>
    {
        var dialog = Assert.IsType<Microsoft.Win32.OpenFileDialog>(ActionTextToolPicker.FileDialog(tool, @"C:\Example\file.txt"));
        Assert.Equal(multiple, dialog.Multiselect); Assert.True(dialog.CheckFileExists); Assert.True(dialog.CheckPathExists);
        Assert.True(dialog.RestoreDirectory); Assert.False(dialog.AddToRecent); Assert.False(dialog.AddExtension);
        Assert.Equal(@"C:\Example", dialog.InitialDirectory); Assert.Equal("file.txt", dialog.FileName);
    });
    [Fact]
    public void Save_path_picker_never_creates_a_test_file_or_prompts_about_overwriting() => host.Invoke(() =>
    {
        var dialog = Assert.IsType<Microsoft.Win32.SaveFileDialog>(ActionTextToolPicker.FileDialog("SelectSavePath", @"C:\Example\new.txt"));
        Assert.False(dialog.CreateTestFile); Assert.False(dialog.CreatePrompt); Assert.False(dialog.OverwritePrompt); Assert.False(dialog.CheckFileExists);
        Assert.True(dialog.CheckPathExists); Assert.True(dialog.RestoreDirectory); Assert.False(dialog.AddToRecent); Assert.False(dialog.AddExtension);
    });
    [Fact]
    public void Folder_picker_uses_a_local_initial_directory_and_remote_multiline_values_are_not_prefilled() => host.Invoke(() =>
    {
        var dialog = Assert.IsType<Microsoft.Win32.OpenFolderDialog>(ActionTextToolPicker.FileDialog("SelectSingleFolder", @"C:\Example"));
        Assert.Equal(@"C:\Example", dialog.InitialDirectory); Assert.False(dialog.Multiselect); Assert.False(dialog.AddToRecent);
        foreach (string value in new[] { "text", "https://example.com/file", @"\\server\folder", "C:\\one\nC:\\two", "C:\\bad\0name" }) Assert.Equal("", ActionTextToolPicker.LocalSeed(value));
    });
    [Fact]
    public void File_results_use_line_separation_and_are_bounded_before_joining()
    {
        Assert.Equal("C:\\a\r\nC:\\b", ActionTextToolPicker.FileResult(["C:\\a", "C:\\b"]));
        Assert.Throws<InvalidDataException>(() => ActionTextToolPicker.FileResult(Enumerable.Repeat("a",10001).ToArray()));
        Assert.Throws<InvalidDataException>(() => ActionTextToolPicker.FileResult([new string('x',262145)]));
    }
    [Fact]
    public void Native_picker_factory_is_refused_in_tests_before_a_dialog_is_shown() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window();
        try { Assert.Throws<InvalidOperationException>(() => ActionTextToolPicker.Pick(owner, new("SelectSingleFile", "", 0, 0), () => false)); }
        finally { owner.Close(); }
    });
}
