using System.Data;
using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionTableTests
{
    internal static ActionVariable Variable() => new() { Name = "table", Type = ActionValueType.Table, TableColumns = [
        new() { Name = "id", Type = ActionValueType.Integer, AutoIncrement = true, Unique = true, AllowNull = false },
        new() { Name = "name", Caption = "Display name", MaxLength = 20, AllowNull = false },
        new() { Name = "total", Type = ActionValueType.Number, Expression = "price * 2" },
        new() { Name = "price", Type = ActionValueType.Number },
        new() { Name = "note" }, new() { Name = "active", Type = ActionValueType.Boolean }, new() { Name = "date", Type = ActionValueType.DateTime },
    ] };
    internal static DataRow Add(DataTable table, string name, double price)
    {
        var row = table.NewRow(); row["name"] = name; row["price"] = price; table.Rows.Add(row); return row;
    }
    [Fact]
    public void Empty_or_declared_tables_are_real_datatables_with_independent_initialization()
    {
        var empty = Assert.IsType<DataTable>(ActionParameters.InitialValue(new() { Name = "empty", Type = ActionValueType.Table })); Assert.Empty(empty.Columns); Assert.Empty(empty.Rows);
        using var table = Assert.IsType<DataTable>(ActionParameters.InitialValue(Variable())); var row = Add(table, "first", 12.5);
        Assert.Equal(0L, row["id"]); Assert.Equal(25d, row["total"]); Assert.Equal("Display name", table.Columns["name"]!.Caption); Assert.Equal(20, table.Columns["name"]!.MaxLength);
        Assert.Equal(typeof(bool), table.Columns["active"]!.DataType); Assert.Equal(typeof(DateTime), table.Columns["date"]!.DataType);
        Assert.Throws<NoNullAllowedException>(() => table.Rows.Add(table.NewRow()));
        using var other = (DataTable)ActionParameters.InitialValue(Variable()); Assert.Empty(other.Rows); Assert.NotSame(table, other);
    }
    [Fact]
    public void Native_column_expressions_recalculate_and_constraints_are_not_bypassed()
    {
        using var table = ActionTables.Create(Variable()); var row = Add(table, "first", 2); Assert.Equal(4d, row["total"]); row["price"] = 3; Assert.Equal(6d, row["total"]);
        Assert.Throws<ArgumentException>(() => Add(table, new string('x', 21), 1));
        var duplicate = table.NewRow(); duplicate["id"] = row["id"]; duplicate["name"] = "another"; Assert.Throws<ConstraintException>(() => table.Rows.Add(duplicate));
    }
    [Theory] [InlineData("$= new System.Data.DataTable()")] [InlineData("[]")] [InlineData("{}")]
    public void Default_values_cannot_restore_or_replace_a_table_and_locate_the_variable(string value)
    {
        var variable = Variable(); variable.DefaultValue = value;
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Variables = [variable] })); Assert.Equal("table", error.VariableName);
    }
    [Theory] [InlineData("duplicate")] [InlineData("formula")] [InlineData("autotext")] [InlineData("length")] [InlineData("type")]
    public void Invalid_column_definitions_fail_without_creating_partial_runtime_tables(string mode)
    {
        var variable = Variable();
        if (mode == "duplicate") variable.TableColumns!.Add(new() { Name = "name" });
        if (mode == "formula") variable.TableColumns![2].Expression = "$= 1 + 2";
        if (mode == "autotext") variable.TableColumns![1].AutoIncrement = true;
        if (mode == "length") variable.TableColumns![1].MaxLength = -1;
        if (mode == "type") variable.TableColumns![1].Type = ActionValueType.Image;
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(new() { Variables = [variable] })); Assert.Equal("table", error.VariableName);
    }
    [Fact]
    public void Table_expression_type_and_row_dictionary_conversion_preserve_values_and_nulls()
    {
        using var table = ActionTables.Create(Variable()); var row = Add(table, "first", 2.5); var values = new Dictionary<string, object> { ["table"] = table };
        Assert.Equal(1, ActionExpression.Evaluate("$= {table}.Rows.Count", values)); Assert.Equal(5d, ActionExpression.Evaluate("$= {table}.Rows[0].Field<double>(\"total\")", values));
        var dictionary = Assert.IsType<Dictionary<string, object>>(ActionParameters.ConvertValue(row, ActionValueType.Dictionary));
        Assert.Equal("first", dictionary["name"]); Assert.Equal(0L, dictionary["id"]); Assert.Equal(5d, dictionary["total"]); Assert.Null(dictionary["note"]);
        dictionary["name"] = "copy"; Assert.Equal("first", row["name"]); Assert.Same(row, ActionParameters.ConvertValue(row, ActionValueType.Any));
    }
    [Fact]
    public void Each_rows_can_bind_to_a_dictionary_or_keep_the_original_datarow()
    {
        foreach (var type in new[] { ActionValueType.Dictionary, ActionValueType.Any })
        {
            var seed = ActionModules.Create(ActionAssignment.Key); seed.Inputs["input"].Value = "$= {table}.Rows.Add(new object[] { null, \"first\", null, 2d, null, true, DateTime.MinValue }).Table.Rows.Add(new object[] { null, \"second\", null, 3d }).Table.Rows.Count";
            var each = ActionModules.Create(ActionEach.Key); each.Inputs["input"].Value = "$= {table}.Rows"; each.Outputs["item"] = "row";
            var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$= \"https://example.com/\" + {row}[\"name\"]"; each.Then = [open];
            var body = new ActionProgram { Variables = [Variable(), new() { Name = "row", Type = type }], Steps = [seed, each] }; var urls = new List<string>();
            var result = ActionFlowRunner.Run(body, new() { OpenUrl = urls.Add }); Assert.True(result.Completed, result.Failure?.Error);
            Assert.Equal(new[] { "https://example.com/first", "https://example.com/second" }, urls);
            if (type == ActionValueType.Any) Assert.IsType<DataRow>(result.Variables["row"]); else Assert.IsType<Dictionary<string, object>>(result.Variables["row"]);
        }
    }
    [Fact]
    public void Only_typed_table_outputs_can_write_tables_and_assignment_is_rejected_before_input_evaluation()
    {
        Assert.True(ActionModules.CanReceive(ActionValueType.Table, ActionValueType.Table)); Assert.True(ActionModules.CanReceive(ActionValueType.Table, ActionValueType.Any)); Assert.False(ActionModules.CanReceive(ActionValueType.Any, ActionValueType.Table));
        var step = ActionModules.Create(ActionAssignment.Key); step.Outputs["output"] = "table";
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(new() { Variables = [Variable()], Steps = [step] }));
        var result = ActionAssignment.Execute(_ => throw new Exception("must not evaluate"), ActionValueType.Table, () => false); Assert.False(result.Success); Assert.False((bool)result.Outputs["isSuccess"]); Assert.False(result.Outputs.ContainsKey("output"));
        using var table = ActionTables.Create(Variable()); Assert.Same(table, ActionParameters.ConvertValue(table, ActionValueType.Table)); Assert.Throws<InvalidDataException>(() => ActionParameters.ConvertValue("[]", ActionValueType.Table));
    }
    [Fact]
    public void Captures_reject_tables_even_when_hidden_in_any_or_a_container()
    {
        using var table = ActionTables.Create(Variable());
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(table, ActionValueType.Table)); Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(table));
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(new List<object> { table }));
        using var json = JsonDocument.Parse("null"); Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Read(json.RootElement, ActionValueType.Table));
    }
    [Fact]
    public void Columns_are_definition_data_but_runtime_rows_are_not_serialized_into_them()
    {
        var variable = Variable(); using var table = ActionTables.Create(variable); Add(table, "runtime-only", 1);
        var copy = ConfigStore.DeepClone(variable); Assert.Equal(variable.TableColumns!.Count, copy.TableColumns!.Count); Assert.NotSame(variable.TableColumns[0], copy.TableColumns[0]);
        using var initialized = ActionTables.Create(copy); Assert.Empty(initialized.Rows);
        string json = (string)ActionExpression.Evaluate("$= JsonConvert.SerializeObject({table})", new Dictionary<string, object> { ["table"] = table });
        Assert.Contains("runtime-only", json); var frozen = ActionCapturedValues.Freeze(json, ActionValueType.Text); Assert.Equal(json, ActionCapturedValues.Read(frozen, ActionValueType.Text));
    }
    [Fact]
    public void Required_table_inputs_offer_table_and_runtime_checked_specified_variables()
    {
        var port = new ActionPort("table", ActionValueType.Table, "Flow_Table", RequireVariable: true);
        foreach (var type in Enum.GetValues<ActionValueType>()) Assert.Equal(type is ActionValueType.Table or ActionValueType.Specified, ActionModules.CanBindInput(port, type));
    }
    [Fact]
    public void Typed_subprogram_output_delivers_a_real_table_and_table_arguments_keep_reference_identity()
    {
        var output = Variable(); output.IsOutput = true;
        var seed = ActionModules.Create(ActionAssignment.Key); seed.Inputs["input"].Value = "$= {table}.Rows.Add(new object[] { null, \"first\", null, 2d }).Table.Rows.Count";
        var producer = new ActionSubprogram { Name = "produce", Variables = [output], Steps = [seed] };
        var argument = Variable(); argument.IsInput = true;
        var change = ActionModules.Create(ActionAssignment.Key); change.Inputs["input"].Value = "$= {table}.Rows[0][\"name\"] = \"changed\"";
        var consumer = new ActionSubprogram { Name = "change", Variables = [argument], Steps = [change] };
        var read = ActionModules.Create("sys:subprogram"); read.SubprogramId = producer.Id; read.Outputs["output:table"] = "result";
        var use = ActionModules.Create("sys:subprogram"); use.SubprogramId = consumer.Id; use.Inputs["input:table"] = new() { Variable = "result" };
        var body = new ActionProgram { Variables = [new() { Name = "result", Type = ActionValueType.Table }], Subprograms = [producer, consumer], Steps = [read, use] };
        var result = ActionFlowRunner.Run(body, new() { OpenUrl = _ => { } }); Assert.True(result.Completed, result.Failure?.Error);
        var table = Assert.IsType<DataTable>(result.Variables["result"]); Assert.Equal("changed", table.Rows[0]["name"]); Assert.Equal(4d, table.Rows[0]["total"]);
    }
}
