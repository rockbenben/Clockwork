using System.Collections;
using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSelectItem(int Index, string Title, string Value, string Full, string Icon = "", string Tooltip = "")
{
    internal string? SearchText { get; init; }
}
public sealed record ActionSelectOperation(int Index, string Title, string Value, bool Global, bool Button, string Icon = "", string Tooltip = "");
public sealed record ActionSelectPlacement(int X, int Y, double Width, double Height);
public sealed class ActionSelectMemory
{
    private readonly Dictionary<string,ActionSelectPlacement> _positions = new(StringComparer.Ordinal);
    private readonly Dictionary<string,long> _versions = new(StringComparer.Ordinal);
    public ActionSelectPlacement? Get(string key) { lock (_positions) return _positions.GetValueOrDefault(key); }
    public void Set(string key, ActionSelectPlacement value) { lock (_positions) { _positions[key] = value; _versions[key] = _versions.GetValueOrDefault(key) + 1; } }
    internal long Version(string key) { lock (_positions) return _versions.GetValueOrDefault(key); }
}
public sealed record ActionSelectRequest(string Type, string Title, string Note, IReadOnlyList<ActionSelectItem> Items,
    IReadOnlyList<int> Defaults, string Location, string MaxSize, string KeepPosition, double AutoCloseSeconds,
    bool NoKeyboard, bool CloseOnDeactivated, string ShowFilter, string Filter, string ImeState, bool RestoreForeground,
    bool AllowEmpty, bool QuickConfirm, bool TopMost, IReadOnlyList<ActionSelectOperation> Operations,
    double FontSize, string FontFamily, double IconSize, string Help)
{
    public object? Owner { get; init; }
    public ActionSelectMemory Memory { get; init; } = new();
    public string MemoryKey { get; init; } = "";
    public string WindowKey { get; init; } = "";
}
public sealed record ActionSelectReply(bool Accepted, IReadOnlyList<int> Indices, string Filter = "", int Operation = -1);

public static class ActionSelect
{
    public const string Key = "sys:select";
    public static readonly string[] Types = ["single", "multi"];
    public static readonly string[] Locations = [..ActionUserInput.Locations,"Manual"];
    public static readonly string[] KeepModes = ["0","3","1","5","7","4","2","6","8"];
    public static readonly ActionModule Module = new(Key,"Kind_choice",[
        new("type",ActionValueType.Text,"Flow_Type","single",Required:true), new("prompt",ActionValueType.Text,"Flow_MsgTitle","请选择",Required:true),
        new("note",ActionValueType.Text,"Ed_Note"), new("items",ActionValueType.Text,"Flow_SelectItems",Required:true),
        new("defaultValue",ActionValueType.Text,"Ed_AskDefault"), new("defaultValueMulti",ActionValueType.Text,"Ed_AskDefault"),
        new("winLocation",ActionValueType.Text,"Flow_WaitLocation","WithMouse1"), new("maxWinSize",ActionValueType.Text,"Flow_SelectSize"),
        new("keepLastPos",ActionValueType.Text,"Flow_SelectKeep","1"), new("autoCloseSeconds",ActionValueType.Number,"Flow_WaitAutoClose","0.0"),
        new("noKeyboard",ActionValueType.Boolean,"Flow_SelectNoKeyboard","false"), new("closeOnDeactivated",ActionValueType.Boolean,"Flow_InputDeactivate","false"),
        new("showFilter",ActionValueType.Text,"Flow_SelectFilter","auto"), new("filterContent",ActionValueType.Text,"Flow_SelectQuery"),
        new("imeState",ActionValueType.Text,"Flow_InputIme","NO_CONTROL"), new("restoreForeground",ActionValueType.Boolean,"Flow_MsgRestore","true"),
        new("allowOkWhenEmpty",ActionValueType.Boolean,"Flow_SelectEmpty","false"), new("enableQuickConfirm",ActionValueType.Boolean,"Flow_SelectQuick","true"),
        new("topMost",ActionValueType.Boolean,"Flow_InputTopMost","true"), new("stopIfCancel",ActionValueType.Boolean,"Flow_SelectStop","true"),
        new("operations",ActionValueType.Text,"Flow_WaitOperations"), new("fontsize",ActionValueType.Number,"Flow_WaitFontSize","12.0",Required:true),
        new("fontfamily",ActionValueType.Text,"Flow_KeyFont"), new("iconsize",ActionValueType.Number,"Flow_WaitIconSize","16.0",Required:true),
        new("windowKey",ActionValueType.Text,"Flow_SelectWindowKey"), new("help",ActionValueType.Text,"Flow_WaitHelp")
    ],[
        new("isSuccess",ActionValueType.Boolean,"Flow_Success"),new("textValue",ActionValueType.Text,"Flow_TextResult"),
        new("selectedIndex",ActionValueType.Integer,"Flow_Index"),new("selectedIndexList",ActionValueType.List,"Flow_SelectIndices"),
        new("multiSelected",ActionValueType.List,"Flow_SelectValues"),new("extraOperation",ActionValueType.Text,"Flow_WaitSelected"),
        new("selectedFullItems",ActionValueType.Any,"Flow_SelectFull"),new("selectedItemTitle",ActionValueType.Text,"Flow_MsgTitle"),
        new("filterContent",ActionValueType.Text,"Flow_SelectQuery")]);
    private static string? FixedType(ActionProgramStep step) => step.Inputs.GetValueOrDefault("type") is { Variable.Length:0 } binding && Types.Contains(binding.Value) ? binding.Value : null;
    public static bool UsesInput(ActionProgramStep step,string key) => step.Module!=Key || (key switch {
        "defaultValue" or "enableQuickConfirm"=>FixedType(step) is not "multi", "defaultValueMulti"=>FixedType(step) is not "single",
        "closeOnDeactivated" or "showFilter" or "filterContent" or "imeState" => step.Inputs.GetValueOrDefault("noKeyboard") is not {Variable.Length:0,Value:"true"}, _=>true });
    public static bool UsesOutput(ActionProgramStep step,string key)=>step.Module!=Key || FixedType(step) is not {} type || key switch {
        "textValue" or "selectedIndex" or "selectedItemTitle"=>type=="single", "multiSelected" or "selectedIndexList"=>type=="multi", _=>true };
    public static (string Key,string Label)[] Choices(string field)=>field switch {
        "type"=>[("single","Flow_SelectSingle"),("multi","Flow_SelectMulti")],
        "winLocation"=>Locations.Select(v=>(v,v=="Manual"?"Flow_SelectManual":"Flow_Wait_"+v)).ToArray(),
        "keepLastPos"=>KeepModes.Select(v=>(v,"Flow_SelectKeep_"+v)).ToArray(),
        "showFilter"=>[("0","Flow_SelectFilterOff"),("1","Flow_SelectFilterOn"),("auto","Flow_SelectFilterAuto")],
        "imeState"=>ActionUserInput.Choices("imeState"),_=>[] };
    public static string Type(string value)=>Types.Contains(value)?value:throw ActionModules.Invalid("type");
    public static string Location(string value)=>Locations.Contains(value)?value:throw ActionModules.Invalid("winLocation");
    public static string Keep(string value)=>KeepModes.Contains(value)?value:throw ActionModules.Invalid("keepLastPos");
    internal static bool Persistent(string mode)=>mode is "2" or "4" or "6" or "8";
    internal static bool KeepsPosition(string mode)=>mode is "1" or "2" or "3" or "4" or "5" or "6";
    internal static bool KeepsWidth(string mode)=>mode is "1" or "2" or "5" or "6" or "7" or "8";
    internal static bool KeepsHeight(string mode)=>mode is "5" or "6" or "7" or "8";
    public static string FilterMode(string value)=>value is "0" or "1" or "auto"?value:throw ActionModules.Invalid("showFilter");
    public static string WindowKey(string value)=>Text(value,"windowKey");
    public static double Timeout(double value)=>double.IsFinite(value)&&value is >=0 and <=86400?value:throw ActionModules.Invalid("autoCloseSeconds");
    public static string Text(string value,string field)=>value.Length<=262144&&!value.Contains('\0')?value:throw ActionModules.Invalid(field);
    public static string Query(string value)=>value.Length<=1024&&!value.Contains('\0')?value:throw ActionModules.Invalid("filterContent");
    public static string Font(string value)=>value.Length<=1024&&value.IndexOfAny([':','/','\\','#'])<0?value:throw ActionModules.Invalid("fontfamily");
    public static double IconSize(double value)=>double.IsFinite(value)&&value is >=1 and <=128?value:throw ActionModules.Invalid("iconsize");
    public static string Size(string value,bool manual=false)
    {
        if(manual){ManualBounds(value);return value;}
        if(value.Length==0)return value;var parts=(value.StartsWith('!')?value[1..]:value).Split(',');
        if(parts.Length!=2)throw ActionModules.Invalid("maxWinSize");foreach(string part in parts)Dimension(part);return value;
    }
    internal static (double Left,double Top,double Right,double Bottom) ManualBounds(string value)
    {
        var parts=value.Split(',');if(parts.Length!=4)throw ActionModules.Invalid("maxWinSize");
        var numbers=new double[4];
        for(int i=0;i<4;i++)if(!double.TryParse(parts[i],NumberStyles.Float,CultureInfo.InvariantCulture,out numbers[i])||!double.IsFinite(numbers[i])||Math.Abs(numbers[i])>40000)throw ActionModules.Invalid("maxWinSize");
        if(numbers[2]<=numbers[0]||numbers[3]<=numbers[1])throw ActionModules.Invalid("maxWinSize");
        return(numbers[0],numbers[1],numbers[2],numbers[3]);
    }
    public static double Dimension(string value)
    {string text=value.Trim();bool percent=text.EndsWith('%');if(percent)text=text[..^1];return double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)&&n>0&&n<=(percent?100:40000)?n:throw ActionModules.Invalid("maxWinSize");}
    public static IReadOnlyList<ActionSelectItem> Items(object? raw)
    {
        var result=new List<ActionSelectItem>();
        if(raw is IDictionary dictionary)
        {
            if(dictionary.Count>10000)throw ActionModules.Invalid("items");
            long length=0;
            foreach(DictionaryEntry entry in dictionary)
            {if(entry.Key is not string key)throw ActionModules.Invalid("items");Text(key,"items");string value=Text((string?)ActionParameters.ConvertValue(entry.Value,ActionValueType.Text)??"","items");length+=(long)key.Length+value.Length;if(length>262144)throw ActionModules.Invalid("items");result.Add(new(result.Count,key,value,key));}
        }
        else
        {
            string text=Text((string?)ActionParameters.ConvertValue(raw,ActionValueType.Text)??"","items");var lines=Split(text);string separator="|";int start=0;
            if(lines.Length>0&&lines[0].StartsWith("|=",StringComparison.Ordinal)){separator=lines[0][2..];start=1;if(separator.Length is 0 or >32)throw ActionModules.Invalid("items");}
            foreach(string line in lines.Skip(start).Where(l=>!string.IsNullOrWhiteSpace(l)))
            {if(result.Count>=10000)throw ActionModules.Invalid("items");var (title,value,icon,tip)=ParseLine(line,separator,false);result.Add(new(result.Count,title,value,line,icon,tip));}
        }
        return result.AsReadOnly();
    }
    private static string[] Split(string text)=>text.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n').Split('\n');
    private static (string Title,string Value,string Icon,string Tip) ParseLine(string line,string separator,bool operation)
    {
        int bar=line.IndexOf(separator,StringComparison.Ordinal);string title=(bar<0?line:line[..bar]).Trim();string value=bar<0?title:line[(bar+separator.Length)..];string icon="",tip="";
        if(title.StartsWith('[')){int end=title.IndexOf(']');if(end<1)throw ActionModules.Invalid(operation?"operations":"items");icon=title[1..end];title=title[(end+1)..].TrimStart();}
        if(bar>=0&&title.EndsWith(')')&&title.LastIndexOf('(') is var at&&at>=0&&title.Length-at-2>=3){tip=title[(at+1)..^1];title=title[..at].TrimEnd();}
        if(bar<0)value=title;
        return(title,value,icon,tip);
    }
    public static IReadOnlyList<ActionSelectOperation> Operations(string source)
    {
        Text(source,"operations");var result=new List<ActionSelectOperation>();
        foreach(string row in Split(source).Where(l=>!string.IsNullOrWhiteSpace(l)))
        {
            if(result.Count>=64)throw ActionModules.Invalid("operations");string line=row.Trim();bool global=line.StartsWith("[=]",StringComparison.Ordinal);if(global)line=line[3..];
            var (title,value,icon,tip)=ParseLine(line,"|",true);bool button=global&&title.StartsWith('!');if(button)title=title[1..];
            if(line.IndexOf('|')<0)value=title;
            if(title.Length==0)throw ActionModules.Invalid("operations");result.Add(new(result.Count,title,value,global,button,icon,tip));
        }
        return result.AsReadOnly();
    }
    public static IReadOnlyList<int> Defaults(IReadOnlyList<ActionSelectItem> items,string type,object? raw)
    {
        var result=new HashSet<int>();
        if(type=="single")
        {string value=Text((string?)ActionParameters.ConvertValue(raw,ActionValueType.Text)??"","defaultValue");var match=items.FirstOrDefault(i=>i.Value==value);if(match!=null)result.Add(match.Index);else if(int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)&&n>=0&&n<items.Count)result.Add(n);}
        else
        {
            if(raw is string text)Text(text,"defaultValueMulti");
            var values=((IReadOnlyList<object>)ActionParameters.ConvertValue(raw??"",ActionValueType.List)).Select(v=>Text((string?)ActionParameters.ConvertValue(v,ActionValueType.Text)??"","defaultValueMulti")).ToArray();
            if(values.Length>10000)throw ActionModules.Invalid("defaultValueMulti");
            if(values.Sum(v=>(long)v.Length)>262144)throw ActionModules.Invalid("defaultValueMulti");
            bool byIndex=values.FirstOrDefault()=="//byIndex";
            if(byIndex){foreach(string value in values.Skip(1))if(int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n)&&n>=0&&n<items.Count)result.Add(n);}
            else{var wanted=values.ToHashSet(StringComparer.Ordinal);foreach(var item in items)if(wanted.Contains(item.Value))result.Add(item.Index);}
        }
        return result.Order().ToArray();
    }
    public static bool Match(string title,string query)
    {
        if(query.StartsWith('!'))return title.Contains(query[1..],StringComparison.OrdinalIgnoreCase);
        bool Sequence(string text,string token){int i=0;foreach(char c in text)if(i<token.Length&&char.ToUpperInvariant(c)==char.ToUpperInvariant(token[i]))i++;return i==token.Length;}
        return query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).All(token=>Sequence(title,token)||Sequence(new string(title.Select(Pinyin.Initial).ToArray()),token)||ActionPinyin.Match(title,token));
    }
    public static Dictionary<string,object> Outputs(ActionSelectRequest request,ActionSelectReply reply)
    {
        Query(reply.Filter);if(reply.Operation< -1)throw ActionModules.Invalid("extraOperation");var indices=reply.Accepted?reply.Indices.Order().ToArray():[];
        if(indices.Distinct().Count()!=indices.Length||indices.Any(i=>i<0||i>=request.Items.Count)||request.Type=="single"&&indices.Length>1)throw ActionModules.Invalid("selectedIndex");
        var operation=reply.Accepted&&reply.Operation>=0?request.Operations.SingleOrDefault(o=>o.Index==reply.Operation)??throw ActionModules.Invalid("extraOperation"):null;
        if(reply.Accepted&&indices.Length==0&&!request.AllowEmpty&&operation?.Global!=true)throw ActionModules.Invalid("selectedIndex");
        var selected=indices.Select(i=>request.Items[i]).ToArray();var first=selected.FirstOrDefault();
        var values=new Dictionary<string,object>{["isSuccess"]=reply.Accepted,["extraOperation"]=operation?.Value??"",["filterContent"]=request.NoKeyboard?"":reply.Filter,
            ["selectedFullItems"]=request.Type=="single"?first?.Full??"":selected.Select(i=>(object)i.Full).ToList()};
        if(request.Type=="single"){values["textValue"]=first?.Value??"";values["selectedIndex"]=(long)(first?.Index??-1);values["selectedItemTitle"]=first?.Title??"";}
        else {values["multiSelected"]=selected.Select(i=>(object)i.Value).ToList();values["selectedIndexList"]=indices.Select(i=>(object)(long)i).ToList();}
        return values;
    }
}
