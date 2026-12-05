using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Native;

public class ActionSiteMapHostTests : IDisposable
{
    private readonly string _workspace=Path.Combine(Path.GetTempPath(),"cw-action-sitemap-"+Guid.NewGuid().ToString("N"));
    internal string Root=>Path.Combine(_workspace,"source");
    internal string Source=>Path.Combine(Root,"_posts","topic.md");
    internal SiteEntry Site=>new(){Name="Example",Hosts=["example.com","localhost:8080"],SourceRoot=Root,PathRules=[new(){Match="^posts/",Replace="_posts/"}]};
    public ActionSiteMapHostTests(){Directory.CreateDirectory(Path.GetDirectoryName(Source)!);File.WriteAllText(Source,"source");}
    public void Dispose()
    {
        string full=Path.GetFullPath(_workspace),temporary=Path.GetFullPath(Path.GetTempPath());
        if(!full.StartsWith(temporary,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("cw-action-sitemap-",StringComparison.Ordinal))throw new InvalidOperationException("unexpected test directory");
        Directory.Delete(full,true);
    }
    [Theory] [InlineData("open")] [InlineData("reveal")] [InlineData("none")]
    public void Mapping_uses_the_shared_table_and_opens_only_when_requested(string mode)
    {
        var calls=new List<string>();var result=ActionSiteMapHost.Execute(new("https://example.com/posts/topic.html",mode),[Site],(operation,path,cancel)=>{Assert.False(cancel());calls.Add(operation+":"+path);},()=>false);
        Assert.True(result.Success,result.Error);Assert.Equal(Source,result.Path);Assert.Equal(mode=="none"?[]:new[]{mode+":"+Source},calls);
    }
    [Fact]
    public void Opening_failure_keeps_the_confirmed_mapping_and_does_not_claim_success()
    {
        var result=ActionSiteMapHost.Execute(new("https://example.com/posts/topic.html","open"),[Site],(_,_,_)=>throw new IOException("denied"),()=>false);
        Assert.False(result.Success);Assert.Equal(Source,result.Path);Assert.Contains("denied",result.Error!);
    }
    [Theory] [InlineData("https://other.example/topic.html",false)] [InlineData("https://example.com/posts/missing.html",true)]
    public void Mapping_failure_never_opens_and_only_a_missing_file_retains_a_calculated_path(string url,bool path)
    {
        var result=ActionSiteMapHost.Execute(new(url,"open"),[Site],(_,_,_)=>throw new Exception("must not open"),()=>false);
        Assert.False(result.Success);Assert.Equal(path?Path.Combine(Root,"_posts","missing.md"):"",result.Path);Assert.NotEmpty(result.Error!);
    }
    [Theory] [InlineData("..%5cneighbor%5cescape.html")] [InlineData("%2e%2e%5cneighbor%5cescape.html")] [InlineData("%00topic.html")]
    public void Decoded_backslashes_cannot_escape_the_source_root(string relative)
    {
        var result=SiteMap.Resolve([Site],"https://example.com/"+relative);
        Assert.Equal(SiteMapError.InvalidPath,result.Error);Assert.Equal("",result.Path);
    }
    [Fact]
    public void A_rewrite_to_a_sibling_directory_cannot_pass_a_prefix_only_root_check()
    {
        string sibling=Path.Combine(_workspace,"source-neighbor");Directory.CreateDirectory(sibling);File.WriteAllText(Path.Combine(sibling,"escape.md"),"outside source");
        var site=Site;site.PathRules=[new(){Match="^.*$",Replace="../source-neighbor/escape.md"}];
        var result=SiteMap.Resolve([site],"https://example.com/topic.html");Assert.Equal(SiteMapError.InvalidPath,result.Error);
    }
    [Fact]
    public void A_drive_root_keeps_its_separator_when_combining_an_index_path()
    {
        var site=Site;site.SourceRoot=Path.GetPathRoot(Source)!;site.IndexFile=Path.GetRelativePath(site.SourceRoot,Source);site.PathRules=[];
        var result=SiteMap.Resolve([site],"https://example.com/");Assert.True(result.Ok,result.Error.ToString());Assert.Equal(Source,result.Path);
    }
    [Fact]
    public void A_bad_rule_reports_its_position_including_disabled_predecessors()
    {
        var site=Site;site.PathRules=[new(){Match="unused",Enabled=false},new(){Match="[",Replace="bad"}];
        var result=SiteMap.Resolve([site],"https://example.com/topic.html");Assert.Equal(SiteMapError.InvalidRule,result.Error);Assert.Equal(2,result.RuleIndex);
        var reply=ActionSiteMapHost.Execute(new("https://example.com/topic.html","none"),[site],(_,_,_)=>{},()=>false);Assert.False(reply.Success);Assert.NotEmpty(reply.Error!);
    }
    [Fact]
    public void A_catastrophic_rewrite_has_a_bounded_match_and_reports_the_rule()
    {
        var site=Site;site.PathRules=[new(){Match="^(a+)+$",Replace="bad"}];
        var result=SiteMap.Resolve([site],"https://example.com/"+new string('a',30000)+"!");Assert.Equal(SiteMapError.InvalidRule,result.Error);Assert.Equal(1,result.RuleIndex);
    }
    [Fact]
    public void Cancellation_between_rules_prevents_a_result_and_opening()
    {
        int checks=0;Assert.Throws<OperationCanceledException>(()=>SiteMap.Resolve([Site],"https://example.com/posts/topic.html",()=>++checks>=3));
        Assert.Throws<OperationCanceledException>(()=>ActionSiteMapHost.Execute(new("https://example.com/posts/topic.html","open"),[Site],(_,_,_)=>throw new Exception("must not open"),()=>true));
    }
    [Fact]
    public void Reveal_preparation_quotes_the_existing_path_without_starting_explorer()
    {
        var info=ActionSiteMapHost.PrepareReveal(Source);Assert.Equal("explorer.exe",info.FileName);Assert.True(info.UseShellExecute);Assert.Equal("/select,\""+Source+"\"",info.Arguments);
        Assert.Throws<FileNotFoundException>(()=>ActionSiteMapHost.PrepareReveal(Path.Combine(Root,"missing.md")));
        Assert.Throws<InvalidOperationException>(()=>ActionSiteMapHost.Open("open",Source,()=>false));
    }
}
