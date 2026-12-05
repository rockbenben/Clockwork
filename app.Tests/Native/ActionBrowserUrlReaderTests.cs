using System.Text;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionBrowserUrlReaderTests
{
    private sealed class NoCopy : ISelectionCopySession
    {
        public uint Process=>77;
        public void Copy(Action beforeCopy)=>beforeCopy();
        public void Dispose(){}
    }
    [Fact]
    public void Production_reader_refuses_real_input_and_clipboard_access_in_tests()=>Assert.Throws<InvalidOperationException>(()=>ActionBrowserUrlReader.Read(()=>false));
    [Theory] [InlineData(null)] [InlineData("")] [InlineData("pwsh")] [InlineData("cmd.exe")] [InlineData("WindowsTerminal")] [InlineData("alacritty")] [InlineData("putty")]
    public void Unknown_processes_and_existing_terminal_copy_exclusions_are_rejected(string? name)=>Assert.Throws<InvalidOperationException>(()=>ActionBrowserUrlReader.CopySession.CheckProcess(name));
    [Theory] [InlineData("chrome")] [InlineData("msedge.exe")] [InlineData("firefox")] [InlineData("brave")]
    public void Browser_processes_use_the_documented_address_copy_chord(string name)=>ActionBrowserUrlReader.CopySession.CheckProcess(name);
    [Fact]
    public void Address_selection_and_copy_use_fixed_chords_and_sample_the_clipboard_between_them()
    {
        var api=new ActionTextOutputNativeTests.Platform();
        using(var input=new ActionBrowserUrlReader.CopySession(new(api,()=>false),77)){
            Assert.Equal(77u,input.Process);input.Copy(()=>api.Calls.Add("clipboard-baseline"));
            Assert.Equal(new[]{"combo:76","clipboard-baseline","combo:67"},api.Calls.Where(c=>c.StartsWith("combo:")||c=="clipboard-baseline"));
        }
        Assert.True(api.Disposed);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Losing_foreground_or_stopping_after_address_selection_prevents_the_copy(bool cancel)
    {
        var api=new ActionTextOutputNativeTests.Platform();bool stopped=false;int enters=0;using var input=new ActionBrowserUrlReader.CopySession(new(api,()=>stopped),77);
        api.OnEnter=()=>{if(++enters==2){if(cancel)stopped=true;else api.ForegroundHandle=43;}};
        bool sampled=false;var error=Record.Exception(()=>input.Copy(()=>sampled=true));
        Assert.NotNull(error);if(cancel)Assert.IsType<OperationCanceledException>(error);else Assert.IsType<InvalidOperationException>(error);
        Assert.False(sampled);Assert.Equal(new[]{"combo:76"},api.Calls.Where(c=>c.StartsWith("combo:")));
    }
    [Fact]
    public void Partial_address_selection_is_repaired_without_attempting_to_copy()
    {
        var api=new ActionTextOutputNativeTests.Platform{Count=1};using var input=new ActionBrowserUrlReader.CopySession(new(api,()=>false),77);
        Assert.Throws<InvalidOperationException>(()=>input.Copy(()=>throw new Exception("must not sample")));
        Assert.Contains("repair-combo",api.Calls);Assert.DoesNotContain("combo:67",api.Calls);
    }
    [Fact]
    public void Held_modifiers_do_not_send_either_chord()
    {
        var api=new ActionTextOutputNativeTests.Platform{Held=true};using var input=new ActionBrowserUrlReader.CopySession(new(api,()=>false),77);
        Assert.Throws<InvalidOperationException>(()=>input.Copy(()=>{}));Assert.DoesNotContain(api.Calls,c=>c.StartsWith("combo:"));Assert.Equal(500,api.Time);
    }
    [Fact]
    public void Copy_reads_the_new_owned_unicode_address_without_capturing_or_restoring_clipboard_data()
    {
        var clipboard=new ActionSelectionTextTests.Clipboard{Data=new(Encoding.Unicode.GetBytes("about:blank\0"))};long now=0;
        var result=ActionBrowserUrlReader.Run(new ActionSelectionTextTests.Input(clipboard),clipboard,()=>false,()=>now,ms=>{now+=ms;return true;});
        Assert.True(result.Success);Assert.Equal("about:blank",result.Url);Assert.Equal(1,clipboard.Reads);Assert.Equal(0,clipboard.Captures);Assert.Equal(0,clipboard.RestoreAttempts);
    }
    [Fact]
    public void Timeout_does_not_consume_a_stale_clipboard_address()
    {
        var clipboard=new ActionSelectionTextTests.Clipboard();long now=0;
        var result=ActionBrowserUrlReader.Run(new NoCopy(),clipboard,()=>false,()=>now,ms=>{now+=ms;return true;});
        Assert.False(result.Success);Assert.Equal(250,now);Assert.Equal(0,clipboard.Reads);Assert.Equal(0,clipboard.Captures);Assert.Equal(0,clipboard.RestoreAttempts);
    }
    [Fact]
    public void A_foreign_clipboard_owner_is_not_read_as_the_requested_browser()
    {
        var clipboard=new ActionSelectionTextTests.Clipboard();var input=new ActionSelectionTextTests.Input(clipboard){AfterCopy=()=>clipboard.Identity=new(11,new(8),88)};
        var result=ActionBrowserUrlReader.Run(input,clipboard,()=>false,()=>0,_=>true);
        Assert.False(result.Success);Assert.Equal(0,clipboard.Reads);Assert.NotEmpty(result.Error!);
    }
    [Fact]
    public void Stop_during_the_clipboard_read_does_not_return_a_late_address()
    {
        bool stop=false;var clipboard=new ActionSelectionTextTests.Clipboard{OnRead=()=>stop=true};
        Assert.Throws<OperationCanceledException>(()=>ActionBrowserUrlReader.Run(new ActionSelectionTextTests.Input(clipboard),clipboard,()=>stop,()=>0,_=>true));
        Assert.Equal(0,clipboard.RestoreAttempts);
    }
}
