using System.Text.Json;
using D365FO.Er.Cli.Tools;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'validate' on the hand-made samples, and on broken copies of them. AOT checks use
/// a fake d365fo, so the tests do not depend on what is installed (CI has no d365fo).
/// </summary>
public sealed class ValidateCommandTests : IDisposable
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    // A model mapping (to model) for the sample data model: a table, a kernel enum, a
    // calculated field with a parameter, and bindings to the model's fields.
    private const string ModelMapping = """
        <?xml version="1.0" encoding="utf-8"?>
        <ERSolutionVersion Number="1" PublicVersionNumber="3.1" VersionStatus="1">
          <Solution>
            <ERSolution ID.="{f6000000-0000-4000-8000-000000000001}" Base="{A1000000-0000-4000-8000-000000000001},3" Name="Sample model mapping">
              <Contents.><Ref. ID.="{F6000000-0000-4000-8000-000000000002}" /></Contents.>
            </ERSolution>
          </Solution>
          <Contents.>
            <ERModelMappingVersion ID.="{F6000000-0000-4000-8000-000000000002},1" Number="1">
              <Mapping>
                <ERModelMapping ID.="{F6000000-0000-4000-8000-000000000002}" DataContainerDescriptor="Payments" Model="{A1000000-0000-4000-8000-000000000002}" ModelName="Sample payment model" ModelVersion="{A1000000-0000-4000-8000-000000000002},5" Name="Payments mapping">
                  <Binding>
                    <ERDataContainerBinding>
                      <Contents.>
                        <ERDataContainerPathBinding ExpressionAsString="Vendors" Path="Lines" />
                        <ERDataContainerPathBinding ExpressionAsString="Vendors.CreditMax" Path="Lines/Amount" />
                        <ERDataContainerPathBinding ExpressionAsString="IF(Blocked = NoYes.Yes, &quot;x&quot;, '$Name'(&quot;pay&quot;))" Path="FileName" />
                      </Contents.>
                    </ERDataContainerBinding>
                  </Binding>
                  <Datasource>
                    <ERModelDefinition>
                      <Contents.>
                        <ERModelItemDefinition><ValueDefinition><ERModelItemValueDefinition Name="Vendors"><ValueSource>
                          <ERTableDataSourceHandler Table="VendTable" />
                        </ValueSource></ERModelItemValueDefinition></ValueDefinition></ERModelItemDefinition>
                        <ERModelItemDefinition><ValueDefinition><ERModelItemValueDefinition Name="NoYes"><ValueSource>
                          <EREnumDataSourceHandler EnumName="NoYes" />
                        </ValueSource></ERModelItemValueDefinition></ValueDefinition></ERModelItemDefinition>
                        <ERModelItemDefinition><ValueDefinition><ERModelItemValueDefinition Name="Blocked"><ValueSource>
                          <ERUserParameterDataSourceHandler ExtendedDataTypeName="CustVendorBlocked" />
                        </ValueSource></ERModelItemValueDefinition></ValueDefinition></ERModelItemDefinition>
                        <ERModelItemDefinition><ValueDefinition><ERModelItemValueDefinition Name="$Name"><ValueSource>
                          <ERModelExpressionItem ExpressionAsString="CONCATENATE(_prefix, &quot;.txt&quot;)">
                            <Parameters><ERParametersDescriptor><Contents.><ERParameterDescriptor Name="_prefix" Type="6" /></Contents.></ERParametersDescriptor></Parameters>
                          </ERModelExpressionItem>
                        </ValueSource></ERModelItemValueDefinition></ValueDefinition></ERModelItemDefinition>
                      </Contents.>
                    </ERModelDefinition>
                  </Datasource>
                </ERModelMapping>
              </Mapping>
            </ERModelMappingVersion>
          </Contents.>
        </ERSolutionVersion>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "validate", Guid.NewGuid().ToString("N"));
    private readonly string _files;

    public ValidateCommandTests()
    {
        _files = Path.Combine(_root, "files");
        Directory.CreateDirectory(_files);
        File.Copy(Sample("data-model.xml"), Path.Combine(_files, "data-model.xml"));
        File.WriteAllText(Path.Combine(_files, "model-mapping.xml"), ModelMapping);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>A fake d365fo: 'get batch' knows the given specs; 'search batch' finds only VendTable, in any casing.</summary>
    private sealed class FakeD365Fo(params string[] known) : IToolRunner
    {
        public List<string> Calls { get; } = [];

        public string? Find(string name) => name == "d365fo" ? @"C:\tools\d365fo.cmd" : null;

        public ToolResult Run(string path, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            Calls.Add(string.Join(' ', arguments));
            var names = arguments.Skip(2).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
            string json;
            if (arguments[0] == "get")
            {
                var items = names.Select(spec => known.Contains(spec, StringComparer.Ordinal)
                    ? $$$"""{"spec":"{{{spec}}}","ok":true,"data":{"name":"{{{spec.Split(':')[1]}}}","model":"Foundation"}}"""
                    : $$$"""{"spec":"{{{spec}}}","ok":false,"error":{"code":"NOT_FOUND"}}""");
                json = $$$"""{"ok":true,"data":{"items":[{{{string.Join(',', items)}}}]}}""";
            }
            else
            {
                var results = names.Select(n => n.Equals("vendtable", StringComparison.OrdinalIgnoreCase)
                    ? $$$"""{"query":"{{{n}}}","count":2,"items":[{"kind":"Class","name":"VendTableType"},{"kind":"Table","name":"VendTable","model":"Foundation"}]}"""
                    : $$$"""{"query":"{{{n}}}","count":0,"items":[]}""");
                json = $$$"""{"ok":true,"data":{"results":[{{{string.Join(',', results)}}}]}}""";
            }

            return new ToolResult(0, json, "", TimedOut: false);
        }
    }

    private CliContext Context(IToolRunner? tools = null, bool index = false)
    {
        var context = new CliContext(tools ?? new FakeD365Fo(), Path.Combine(_root, index ? "index.sqlite" : "no-index.sqlite"));
        if (index)
        {
            Assert.True(CliApp.Run(["index", "add", _files], context).Ok);
        }

        return context;
    }

    private static JsonElement Validate(CliContext context, params string[] args)
    {
        var json = JsonDocument.Parse(CliApp.Run(["validate", .. args], context).ToJson()).RootElement;
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private static string[] Codes(JsonElement data) =>
        data.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()!).ToArray();

    private string Broken(string sample, string from, string to)
    {
        var text = File.ReadAllText(sample);
        Assert.Contains(from, text);
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(path, text.Replace(from, to));
        return path;
    }

    private string MappingFile => Path.Combine(_files, "model-mapping.xml");

    [Fact]
    public void A_good_mapping_is_valid_with_the_index_and_d365fo()
    {
        var tools = new FakeD365Fo("table:VendTable", "edt:CustVendorBlocked");
        var data = Validate(Context(tools, index: true), MappingFile);

        Assert.True(data.GetProperty("valid").GetBoolean(), data.ToString());
        Assert.Empty(Codes(data));
        Assert.Equal("index", data.GetProperty("checks").GetProperty("references").GetString());
        Assert.Equal("d365fo", data.GetProperty("checks").GetProperty("aot").GetString());

        // NoYes is a kernel enum: d365fo has no AOT file for it, so it is not asked.
        Assert.DoesNotContain(tools.Calls, c => c.Contains("NoYes"));
    }

    [Fact]
    public void Without_an_index_and_d365fo_the_checks_say_what_was_skipped()
    {
        var data = Validate(Context(), MappingFile, "--aot", "off");

        Assert.True(data.GetProperty("valid").GetBoolean());
        Assert.StartsWith("skipped", data.GetProperty("checks").GetProperty("references").GetString());
        Assert.StartsWith("skipped", data.GetProperty("checks").GetProperty("aot").GetString());
        Assert.Equal(["AOT_NOT_CHECKED"], Codes(data));
    }

    [Fact]
    public void A_binding_to_a_field_that_the_model_does_not_have_is_an_error()
    {
        var file = Broken(MappingFile, "Path=\"Lines/Amount\"", "Path=\"Lines/Amout\"");
        var data = Validate(Context(index: true), file, "--aot", "off");

        Assert.False(data.GetProperty("valid").GetBoolean());
        var issue = data.GetProperty("issues")[0];
        Assert.Equal("MODEL_PATH_NOT_FOUND", issue.GetProperty("code").GetString());
        Assert.Equal("Lines/Amout", issue.GetProperty("path").GetString());
        Assert.Contains("'Amout' in the record 'Line'", issue.GetProperty("message").GetString());
    }

    [Fact]
    public void A_model_that_is_not_in_the_index_is_a_warning()
    {
        // Model and ModelVersion both name the model.
        var file = Broken(MappingFile, "{A1000000-0000-4000-8000-000000000002}", "{A1000000-0000-4000-8000-0000000000FF}");
        var data = Validate(Context(index: true), file, "--aot", "off");

        Assert.True(data.GetProperty("valid").GetBoolean());
        Assert.Contains("REFERENCE_NOT_INDEXED", Codes(data));
    }

    [Fact]
    public void A_model_version_that_is_not_in_the_index_is_a_warning()
    {
        var file = Broken(MappingFile, "ModelVersion=\"{A1000000-0000-4000-8000-000000000002},5\"", "ModelVersion=\"{A1000000-0000-4000-8000-000000000002},9\"");
        var data = Validate(Context(index: true), file, "--aot", "off");

        Assert.Contains("VERSION_NOT_INDEXED", Codes(data));
    }

    [Fact]
    public void Unknown_AOT_names_are_warnings_and_other_casing_is_found()
    {
        var file = Broken(MappingFile, "Table=\"VendTable\"", "Table=\"VENDTABLE\"");
        file = Broken(file, "ExtendedDataTypeName=\"CustVendorBlocked\"", "ExtendedDataTypeName=\"NoSuchEdt\"");
        var tools = new FakeD365Fo("table:VendTable");
        var data = Validate(Context(tools), file);

        var issue = Assert.Single(data.GetProperty("issues").EnumerateArray());
        Assert.Equal("AOT_NAME_NOT_FOUND", issue.GetProperty("code").GetString());
        Assert.Equal("Blocked", issue.GetProperty("path").GetString());
        Assert.Contains("EDT 'NoSuchEdt'", issue.GetProperty("message").GetString());
        Assert.Contains(tools.Calls, c => c.StartsWith("search batch", StringComparison.Ordinal));
    }

    [Fact]
    public void A_formula_that_uses_an_unknown_name_is_a_warning()
    {
        var file = Broken(MappingFile, "ExpressionAsString=\"Vendors.CreditMax\"", "ExpressionAsString=\"Vendor.CreditMax\"");
        var data = Validate(Context(), file, "--aot", "off");

        var issue = data.GetProperty("issues").EnumerateArray().Single(i => i.GetProperty("code").GetString() == "FORMULA_NAME_NOT_FOUND");
        Assert.Equal("Lines/Amount", issue.GetProperty("path").GetString());
        Assert.Contains("'Vendor'", issue.GetProperty("message").GetString());
    }

    [Fact]
    public void A_format_binding_to_a_missing_element_is_an_error()
    {
        var file = Broken(Sample("format.xml"), "Component=\"{b2000000-0000-4000-8000-0000000000f3}\" ExpressionAsString=\"model.Lines.Amount\"",
            "Component=\"{b2000000-0000-4000-8000-0000000000aa}\" ExpressionAsString=\"model.Lines.Amount\"");
        var data = Validate(Context(), file, "--aot", "off");

        Assert.False(data.GetProperty("valid").GetBoolean());
        var issue = data.GetProperty("issues")[0];
        Assert.Equal("BINDING_TARGET_MISSING", issue.GetProperty("code").GetString());
        Assert.Equal("{B2000000-0000-4000-8000-0000000000AA}", issue.GetProperty("path").GetString());
    }

    [Fact]
    public void Format_sample_is_valid_and_its_validation_rules_are_checked()
    {
        var good = Validate(Context(new FakeD365Fo("table:VendTable")), Sample("format.xml"));
        Assert.True(good.GetProperty("valid").GetBoolean());
        Assert.Empty(Codes(good));

        // The rule's condition uses an unknown name; its caption, "Mapping validations", is not checked.
        var file = Broken(Sample("format.xml"), "model.Lines.Amount &gt; 0", "lines.Amount &gt; 0");
        var data = Validate(Context(), file, "--aot", "off");
        var issue = data.GetProperty("issues").EnumerateArray().Single(i => i.GetProperty("code").GetString() == "FORMULA_NAME_NOT_FOUND");
        Assert.Contains("'lines'", issue.GetProperty("message").GetString());
    }

    [Fact]
    public void Data_sources_with_the_same_path_or_a_missing_parent_are_reported()
    {
        var file = Broken(Sample("format.xml"), "Name=\"Vendors\"", "Name=\"model\"");
        file = Broken(file, "ParentPath=\"model\"", "ParentPath=\"nothing/x\"");
        var data = Validate(Context(), file, "--aot", "off");

        Assert.Contains("DUPLICATE_DATA_SOURCE", Codes(data));
        Assert.Contains("DATA_SOURCE_PARENT_MISSING", Codes(data));
    }

    [Fact]
    public void Max_issues_limits_the_list_and_bad_arguments_fail()
    {
        var file = Broken(MappingFile, "Path=\"Lines/Amount\"", "Path=\"X/Y\"");
        file = Broken(file, "Path=\"FileName\"", "Path=\"Z\"");
        var data = Validate(Context(index: true), file, "--aot", "off", "--max-issues", "1");
        Assert.Equal(1, data.GetProperty("issues").GetArrayLength());
        Assert.Equal(2, data.GetProperty("limits").GetProperty("omittedIssues").GetInt32());   // an error and AOT_NOT_CHECKED
        Assert.Equal(2, data.GetProperty("counts").GetProperty("errors").GetInt32());

        string Code(params string[] args) =>
            JsonDocument.Parse(CliApp.Run(["validate", .. args], Context()).ToJson()).RootElement.GetProperty("error").GetProperty("code").GetString()!;
        Assert.Equal("MISSING_ARGUMENT", Code());
        Assert.Equal("INVALID_ARGUMENT", Code(MappingFile, "--aot", "maybe"));
        Assert.Equal("INVALID_ARGUMENT", Code(MappingFile, "--max-issues", "0"));
        Assert.Equal("FILE_NOT_FOUND", Code(Path.Combine(_root, "none.xml")));
    }

    [Fact]
    public void Formula_names_skip_text_functions_members_and_relations()
    {
        static string[] Names(string formula) => [.. D365FO.Er.Cli.Validation.Validator.Names(formula)];

        Assert.Equal(["model"], Names("FORMAT(\"%1 x\", model.Lines.'$Total')"));
        Assert.Equal(["Table"], Names("Table.<Relations.Other.Name"));
        Assert.Equal(["#Common/$Rate"], Names("'#Common/$Rate' * 2"));
        Assert.Equal(["e"], Names("@\"GER_LABEL:X\" & e"));
        Assert.Equal(["x"], Names("x.Field = 'Enum'.23-Value").Take(1));
        Assert.DoesNotContain("Value", Names("x.Field = 'Enum'.23-Value"));
        Assert.Empty(Names("'"));
    }
}
