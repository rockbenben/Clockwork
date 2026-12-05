using System.Data;
using System.Globalization;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionTableColumn
{
    public string Name { get; set; } = "";
    public string Caption { get; set; } = "";
    public ActionValueType Type { get; set; } = ActionValueType.Text;
    public bool AllowNull { get; set; } = true;
    public bool Unique { get; set; }
    public bool AutoIncrement { get; set; }
    public int MaxLength { get; set; }
    public string Expression { get; set; } = "";
}

public static class ActionTables
{
    public static readonly ActionValueType[] ColumnTypes = [ActionValueType.Text, ActionValueType.Integer, ActionValueType.Number, ActionValueType.Boolean, ActionValueType.DateTime, ActionValueType.Any];
    public static DataTable Create(ActionVariable variable)
    {
        if (variable.DefaultValue.Length > 0) throw ActionModules.Invalid(Strings.Get("Flow_TableNoDefault"));
        var columns = variable.TableColumns ?? [];
        if (columns.Count > 256) throw ActionModules.Invalid("Table columns");
        var table = new DataTable(variable.Name) { Locale = CultureInfo.InvariantCulture };
        try
        {
            foreach (var column in columns)
            {
                if (column == null || string.IsNullOrWhiteSpace(column.Name) || column.Name != column.Name.Trim() || column.Name.Length > 256 || column.Name.Contains('\0')
                    || column.Caption == null || column.Caption.Length > 2048 || column.Expression == null || column.Expression.Length > 65536
                    || !ColumnTypes.Contains(column.Type) || column.MaxLength < 0 || column.MaxLength != 0 && column.Type != ActionValueType.Text
                    || column.AutoIncrement && column.Type != ActionValueType.Integer) throw ActionModules.Invalid(column?.Name ?? "Table column");
                var type = column.Type switch { ActionValueType.Text => typeof(string), ActionValueType.Integer => typeof(long), ActionValueType.Number => typeof(double), ActionValueType.Boolean => typeof(bool), ActionValueType.DateTime => typeof(DateTime), _ => typeof(object) };
                var data = new DataColumn(column.Name, type) { Caption = column.Caption.Length == 0 ? column.Name : column.Caption,
                    AllowDBNull = column.AllowNull, Unique = column.Unique, AutoIncrement = column.AutoIncrement };
                if (column.Type == ActionValueType.Text) data.MaxLength = column.MaxLength == 0 ? -1 : column.MaxLength;
                table.Columns.Add(data);
            }
            // Expressions are applied after all columns exist, so forward references resolve normally.
            for (int i = 0; i < columns.Count; i++) table.Columns[i].Expression = columns[i].Expression;
            return table;
        }
        catch { table.Dispose(); throw; }
    }
    public static Dictionary<string, object> Row(DataRow row)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (DataColumn column in row.Table.Columns) { var value = row[column]; values.Add(column.ColumnName, value == DBNull.Value ? null! : value); }
        return values;
    }
}
