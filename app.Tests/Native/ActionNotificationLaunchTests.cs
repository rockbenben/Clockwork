using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Native;

public class ActionNotificationLaunchTests
{
    [Theory] [InlineData("notepad.exe file.txt","notepad.exe","file.txt")]
    [InlineData("\"C:\\Program Files\\tool.exe\" --flag","C:\\Program Files\\tool.exe","--flag")]
    [InlineData("https://example.com","https://example.com","")]
    public void Run_commands_split_a_quoted_program_or_first_token_without_a_command_interpreter(string text,string target,string arguments)
    {
        var info=ActionNotificationLaunch.Prepare("run",text,@"C:\Clockwork\Clockwork.exe",_=>false);
        Assert.Equal(target,info.FileName);Assert.Equal(arguments,info.Arguments);Assert.True(info.UseShellExecute);Assert.Equal(@"C:\Clockwork",info.WorkingDirectory);
    }
    [Fact]
    public void Existing_unquoted_paths_and_open_targets_remain_whole()
    {
        const string path=@"C:\A Folder\file.txt";
        Assert.Equal(path,ActionNotificationLaunch.Prepare("run",path,@"C:\Clockwork.exe",p=>p==path).FileName);
        Assert.Equal(path,ActionNotificationLaunch.Prepare("open",path,@"C:\Clockwork.exe",_=>false).FileName);
    }
    [Theory] [InlineData("\"unterminated")][InlineData("notepad.exe\r\nother")][InlineData("\0")]
    public void Malformed_native_commands_fail_before_any_launch(string text)=>Assert.Throws<InvalidDataException>(()=>ActionNotificationLaunch.Prepare("run",text,@"C:\Clockwork.exe",_=>false));
    [Fact]
    public void Self_launches_and_production_native_launch_in_tests_are_rejected()
    {
        Assert.Throws<InvalidOperationException>(()=>ActionNotificationLaunch.Prepare("run","Clockwork.exe",@"C:\Clockwork.exe",_=>false));
        Assert.Throws<InvalidOperationException>(()=>ActionNotificationLaunch.Execute(new("run","notepad.exe")));
    }
}
