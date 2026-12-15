using System.Text.Json;
using System.Xml.Linq;
using D365FO.Er.Cli.Formulas;
using D365FO.Er.Cli.Scaffolding;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'scaffold mapping --spec': data sources, calculated fields, group-by and bindings,
/// with path types from the spec (no d365fo) and from a fake d365fo.
/// </summary>
public sealed class MappingScaffoldTests : IDisposable
{
    private const string Model = """
        { "records": [
            { "name": "Invoice", "root": true, "fields": [
              { "name": "Number", "type": "string" },
              { "name": "Date", "type": "date" },
              { "name": "Customer", "type": "record", "of": "Party" },
              { "name": "Lines", "type": "list", "of": "Line" },
              { "name": "Totals", "type": "list", "of": "Total" } ] },
            { "name": "Party", "fields": [ { "name": "Postal Code", "type": "string" } ] },
            { "name": "Line", "fields": [ { "name": "Amount", "type": "real" }, { "name": "Qty", "type": "integer" } ] },
            { "name": "Total", "fields": [ { "name": "Qty", "type": "integer" }, { "name": "Amount", "type": "real" }, { "name": "Count", "type": "integer" } ] } ] }
        """;

    private const string Mapping = """
        { "datasources": [
            { "name": "Source", "object": "MyDP", "rdp": true },
            { "name": "Enums", "container": true },
            { "name": "NoYes", "parent": "Enums", "enum": "NoYes" },
            { "name": "Cust", "tableRecords": "CustTable", "crossCompany": true },
            { "name": "CustStatic", "table": "CustTable" },
            { "name": "$Header", "formula": "FIRSTORNULL(Source.getHeader)" },
            { "name": "$Lines", "formula": "WHERE(Source.getLines, Source.getLines.Show = Enums.NoYes.Yes)" },
            { "name": "$Name", "parent": "Enums", "formula": "@.NoYes.Yes = Enums.NoYes.No" },
            { "name": "$ByQty", "groupBy": "$Lines", "fields": [ "Qty" ],
              "aggregations": [ { "name": "Total", "field": "Amount" }, { "name": "Count", "function": "count", "field": "Amount" } ] } ],
          "bindings": {
            "Number": "'$Header'.InvoiceId",
            "Date": "'$Header'.InvoiceDate",
            "Customer/Postal Code": "'$Header'.InvoiceId & \"-1\"",
            "Lines": "'$Lines'",
            "Lines/Amount": "'$Lines'.Amount * 2",
            "Totals": "'$ByQty'",
            "Totals/Qty": "'$ByQty'.grouped.Qty",
            "Totals/Amount": "'$ByQty'.aggregated.Total",
            "Totals/Count": "'$ByQty'.aggregated.Count" },
          "types": {
            "Source/getHeader": "list", "Source/getHeader/InvoiceId": "string", "Source/getHeader/InvoiceDate": "date",
            "Source/getLines": "list", "Source/getLines/Show": "enum", "Source/getLines/Amount": "real", "Source/getLines/Qty": "integer",
            "CustStatic/find()": "record" } }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "mapping", Guid.NewGuid().ToString("N"));
    private readonly CliContext _context;

    public MappingScaffoldTests()
    {
        Directory.CreateDirectory(_root);
        _context = new CliContext(new NoTools(), IndexPath: Path.Combine(_root, "no-index.sqlite"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NoTools : IToolRunner
    {
        public string? Find(string name) => null;

        public ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout) => throw new InvalidOperationException("must not run");
    }

    private JsonElement Run(params string[] args) => JsonDocument.Parse(CliApp.Run(args, _context).ToJson()).RootElement;

    private string File(string json)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".json");
        System.IO.File.WriteAllText(path, json);
        return path;
    }

    private string ModelFile()
    {
        var json = Run("scaffold", "model", "--name", "Invoice model", "--provider", "Test", "--spec", File(Model), "--out", _root + Path.DirectorySeparatorChar);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data").GetProperty("file").GetString()!;
    }

    private JsonElement Scaffold(string spec, params string[] more) =>
        Run(["scaffold", "mapping", "--model", ModelFile(), "--name", "Invoice mapping", "--provider", "Test", "--spec", File(spec),
            "--aot", "off", "--out", _root + Path.DirectorySeparatorChar, .. more]);

    private static XElement Item(XElement root, string name) =>
        root.Descendants("ERModelItemValueDefinition").Single(e => (string?)e.Attribute("Name") == name).Element("ValueSource")!.Elements().Single();

    private static XElement Binding(XElement root, string path) =>
        root.Descendants("ERDataContainerPathBinding").Single(e => (string?)e.Attribute("Path") == path);

    [Fact]
    public void Spec_writes_data_sources_and_bindings_that_validate_and_check()
    {
        var json = Scaffold(Mapping);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        var data = json.GetProperty("data");
        Assert.Equal(9, data.GetProperty("details").GetProperty("datasources").GetInt32());
        Assert.Equal(9, data.GetProperty("details").GetProperty("bindings").GetInt32());
        Assert.Equal(["Lines/Qty"], data.GetProperty("details").GetProperty("unbound").EnumerateArray().Select(e => e.GetString()));

        var file = data.GetProperty("file").GetString()!;
        var root = XDocument.Load(file).Root!;

        // Handlers and their attributes.
        Assert.Equal("""<ERObjectDataSourceHandler ClassName="MyDP" SRSAttributeSupport="1" />""", Item(root, "Source").ToString());
        Assert.Equal("EREmptyContainerDataSourceHandler", Item(root, "Enums").Name.LocalName);
        Assert.Equal("""<EREnumDataSourceHandler EnumName="NoYes" />""", Item(root, "NoYes").ToString());
        Assert.Equal("""<ERTableDataSourceHandler IsCrossCompany="1" Table="CustTable" />""", Item(root, "Cust").ToString());
        Assert.Equal("""<ERTableDataSource Table="CustTable" />""", Item(root, "CustStatic").ToString());
        Assert.Equal("Enums", root.Descendants("ERModelItemDefinition")
            .Single(e => e.Descendants("ERModelItemValueDefinition").Single().Attribute("Name")!.Value == "NoYes").Attribute("ParentPath")!.Value);

        // A calculated field: text and tree.
        var header = Item(root, "$Header");
        Assert.Equal("FIRSTORNULL(Source.getHeader)", header.Attribute("ExpressionAsString")!.Value);
        Assert.Equal("1", header.Attribute("SyntaxVersion")!.Value);
        Assert.Equal("ERExpressionListFirstOrNull", header.Element("Expression")!.Elements().Single().Name.LocalName);

        // '@' in a calculated field is its parent.
        Assert.Contains("ItemPath=\"Enums/NoYes/Yes\"", Item(root, "$Name").ToString());

        // Group-by.
        var group = Item(root, "$ByQty");
        Assert.Equal("$Lines", group.Attribute("ListToGroup")!.Value);
        Assert.Equal(["$Lines/Amount|Total|1", "$Lines/Amount|Count|4"], group.Descendants("ERModelGroupByAggregation")
            .Select(a => $"{a.Attribute("FieldPath")!.Value}|{a.Attribute("Name")!.Value}|{a.Attribute("SelectionField")!.Value}"));
        Assert.Equal("$Lines/Qty", group.Descendants("ERModelGroupByFieldReference").Single().Attribute("FieldPath")!.Value);

        // Bindings: the target type adapts the root.
        Assert.Equal("ERExpressionStringItemValue", Binding(root, "Number").Element("Expression")!.Elements().Single().Name.LocalName);
        Assert.Equal("ERExpressionRealAdapter", Binding(root, "Lines/Amount").Element("Expression")!.Elements().Single().Name.LocalName);
        Assert.Equal("ERExpressionIntItemValue", Binding(root, "Totals/Count").Element("Expression")!.Elements().Single().Name.LocalName);
        Assert.Contains("ItemPath=\"$ByQty/grouped/Qty\"", Binding(root, "Totals/Qty").ToString());

        // A group-by is a list of groups, so a list field is bound to it.
        Assert.Equal("ERExpressionListItemValue", Binding(root, "Totals").Element("Expression")!.Elements().Single().Name.LocalName);

        // validate accepts the file, and every stored tree matches its text.
        var validate = Run("validate", file, "--aot", "off");
        Assert.True(validate.GetProperty("data").GetProperty("valid").GetBoolean(), validate.ToString());
        var check = Run("formula", "check", file).GetProperty("data");
        Assert.Equal(check.GetProperty("formulas").GetInt32(), check.GetProperty("same").GetInt32());
        Assert.Equal(12, check.GetProperty("formulas").GetInt32());
    }

    [Fact]
    public void Errors_are_listed_with_where_and_nothing_is_written()
    {
        var spec = Mapping
            .Replace("\"'$Header'.InvoiceId\"", "\"'$Header'.NoSuchField\"")
            .Replace("\"Date\": ", "\"NoSuchModelField\": ")
            .Replace("\"fields\": [ \"Qty\" ]", "\"fields\": [ \"Nope\" ]");
        var json = Scaffold(spec);
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal("MAPPING_ERRORS", json.GetProperty("error").GetProperty("code").GetString());
        var errors = json.GetProperty("data").GetProperty("errors").EnumerateArray()
            .Select(e => $"{e.GetProperty("at").GetString()}|{e.GetProperty("code").GetString()}").ToList();
        Assert.Contains("datasources/$ByQty|UNKNOWN_PATH", errors);
        Assert.Contains("bindings/Number|UNKNOWN_PATH", errors);
        Assert.Contains("bindings/NoSuchModelField|PATH_NOT_FOUND", errors);
        Assert.Empty(Directory.GetFiles(_root, "Invoice mapping*.xml"));
    }

    [Theory]
    [InlineData("""{ "datasources": [ { "name": "A" } ] }""", "give exactly one of")]
    [InlineData("""{ "datasources": [ { "name": "A", "table": "T", "class": "C" } ] }""", "give exactly one of")]
    [InlineData("""{ "datasources": [ { "name": "A", "table": "T" }, { "name": "A", "table": "U" } ] }""", "two data sources")]
    [InlineData("""{ "datasources": [ { "name": "A", "parent": "Nope", "table": "T" } ] }""", "is not a data source")]
    [InlineData("""{ "datasources": [ { "name": "A", "table": "T", "rdp": true } ] }""", "only for an object")]
    [InlineData("""{ "datasources": [ { "name": "A", "table": "T", "crossCompany": true } ] }""", "only for a tableRecords")]
    [InlineData("""{ "datasources": [ { "name": "G", "groupBy": "L", "fields": [] } ] }""", "at least one field")]
    [InlineData("""{ "datasources": [ { "name": "G", "groupBy": "L", "fields": [ "X" ], "aggregations": [ { "field": "X", "function": "avg" } ] } ] }""", "unknown function")]
    [InlineData("""{ "bindings": { "Number": 1 } }""", "not empty")]
    [InlineData("""{ "types": { "A": "text" } }""", "use one of")]
    public void Bad_mapping_spec_is_refused(string spec, string message)
    {
        var json = Scaffold(spec);
        Assert.Equal("INVALID_SPEC", json.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains(message, json.GetProperty("error").GetProperty("message").GetString());
    }

    // ---- Types from d365fo ----

    /// <summary>A fake d365fo with one table, one RDP class and EDTs.</summary>
    private sealed class FakeD365fo : IToolRunner
    {
        public List<string> Calls { get; } = [];

        public string? Find(string name) => name == "d365fo" ? "d365fo" : null;

        public ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            var call = string.Join(' ', arguments);
            Calls.Add(call);
            var json = call switch
            {
                "get table LineTmp --brief --output json" => """
                    {"ok":true,"data":{"fields":[{"name":"ItemId","type":"String","edt":"ItemId"},{"name":"Amount","type":"Real"},
                      {"name":"Show","type":"Enum","enumType":"NoYes"}],"relations":[{"name":"Item","relatedTable":"InventTable"}]}}
                    """,
                "get table LineTmp --include methods --output json" => """{"ok":true,"data":{"Methods":[]}}""",
                "get table InventTable --brief --output json" => """{"ok":true,"data":{"fields":[{"name":"NameAlias","type":"String"}],"relations":[]}}""",
                "get table InventTable --include methods --output json" => """
                    {"ok":true,"data":{"Methods":[{"Name":"itemName","ReturnType":{"TypeName":"ItemName","Type":"ExtendedDataType"}},
                      {"Name":"find","ReturnType":{"TypeName":"InventTable","Type":"Record"}}]}}
                    """,
                "get class MyDP --output json" => """
                    {"ok":true,"data":{"Methods":[{"Name":"getLines","ReturnType":{"TypeName":"LineTmp","Type":"Record"}},
                      {"Name":"run","ReturnType":{"TypeName":"void","Type":"Void"}},
                      {"Name":"isDone","ReturnType":{"TypeName":"boolean","Type":"Enum"}},
                      {"Name":"lineId","ReturnType":{"TypeName":"RecId","Type":"ExtendedDataType"}},
                      {"Name":"total","ReturnType":{"TypeName":"AmountMST","Type":"ExtendedDataType"}}]}}
                    """,
                _ when call.StartsWith("get batch", StringComparison.Ordinal) => Batch(arguments),
                _ => """{"ok":false,"error":{"code":"NOT_FOUND"}}""",
            };
            return new ToolResult(0, json, "", TimedOut: false);
        }

        private static string Batch(IReadOnlyList<string> arguments)
        {
            Assert.True(arguments.Count(a => a.StartsWith("edt:", StringComparison.Ordinal)) <= 10, "get batch takes at most 10 objects");
            var items = arguments.Where(a => a.StartsWith("edt:", StringComparison.Ordinal)).Select(a => a[4..]).Select(n => n switch
            {
                "ItemName" => """{"name":"ItemName","ok":true,"data":{"baseType":"String"}}""",
                "AmountMST" => """{"name":"AmountMST","ok":true,"data":{"baseType":"Real"}}""",
                _ => $$"""{"name":"{{n}}","ok":false}""",
            });
            return "{\"ok\":true,\"data\":{\"items\":[" + string.Join(',', items) + "]}}";
        }
    }

    [Fact]
    public void D365fo_types_tables_classes_relations_and_rdp_lists()
    {
        var spec = MappingSpec.Parse(JsonDocument.Parse("""
            { "datasources": [
                { "name": "DP", "object": "MyDP", "rdp": true },
                { "name": "Plain", "object": "MyDP" },
                { "name": "Items", "table": "InventTable" },
                { "name": "ItemRecords", "tableRecords": "InventTable" },
                { "name": "$First", "formula": "FIRSTORNULL(DP.getLines)" } ] }
            """).RootElement);
        var tools = new FakeD365fo();
        var resolver = new MappingTypeResolver(spec, D365foAotTypes.Create(tools));
        ErType? Type(string path) => resolver.Resolve(MappingTypeResolver.Split(path));

        Assert.Equal(ErType.RecordList, Type("DP/getLines"));
        Assert.Equal(ErType.Record, Type("Plain/getLines()"));
        Assert.Equal(ErType.String, Type("DP/getLines/ItemId"));
        Assert.Equal(ErType.Enum, Type("DP/getLines/Show"));
        Assert.Equal(ErType.Int64, Type("DP/getLines/RecId"));
        Assert.Equal(ErType.String, Type("DP/getLines/>Relations/Item/itemName()"));
        Assert.Equal(ErType.Record, Type("DP/getLines/>Relations/Item/find()"));
        Assert.Equal(ErType.Boolean, Type("Plain/isDone()"));
        Assert.Equal(ErType.Int64, Type("Plain/lineId()"));
        Assert.Equal(ErType.Real, Type("Plain/total()"));
        Assert.Null(Type("Plain/run()"));
        Assert.Null(Type("DP/getLines/NoSuchField"));
        Assert.Null(Type("DP/getLines/>Relations/NoSuchRelation"));
        Assert.Equal(ErType.Real, Type("$First/Amount"));

        // "Table" gives the static methods; "Table records" is a list of records.
        Assert.Equal(ErType.Record, Type("Items"));
        Assert.Equal(ErType.Record, Type("Items/find()"));
        Assert.Equal(ErType.String, Type("Items/find()/NameAlias"));
        Assert.Null(Type("Items/NameAlias"));
        Assert.Equal(ErType.RecordList, Type("ItemRecords"));
        Assert.Equal(ErType.String, Type("ItemRecords/NameAlias"));

        // Each object is read once.
        Assert.Single(tools.Calls, c => c == "get class MyDP --output json");
        Assert.Single(tools.Calls, c => c == "get table LineTmp --brief --output json");
    }

    [Fact]
    public void A_calculated_field_that_uses_itself_is_an_error()
    {
        var spec = MappingSpec.Parse(JsonDocument.Parse("""
            { "datasources": [ { "name": "$A", "formula": "'$B'" }, { "name": "$B", "formula": "'$A'" } ] }
            """).RootElement);
        var resolver = new MappingTypeResolver(spec, null);
        var ex = Assert.Throws<FormulaException>(() => resolver.Compile(spec.DataSources[0]));
        Assert.Equal("UNKNOWN_PATH", ex.Code);
    }

    [Fact]
    public void Split_reads_escaped_slashes() =>
        Assert.Equal(["a", "b/c", "d"], MappingTypeResolver.Split("a/b\\/c/d"));
}
