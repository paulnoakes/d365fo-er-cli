using System.Text.Json;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests 'd365fo-er info' on the hand-made samples in tests/samples.
/// The samples are not Microsoft configurations; they copy only the shape of the XML.
/// </summary>
public class InfoCommandTests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    private static JsonElement Info(params string[] args) =>
        JsonDocument.Parse(CliApp.Run(["info", .. args]).ToJson()).RootElement;

    private static JsonElement Data(string sample)
    {
        var json = Info(Sample(sample));
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        Assert.Equal("info", json.GetProperty("command").GetString());
        return json.GetProperty("data");
    }

    private static JsonElement Component(JsonElement data, string kind) =>
        data.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("kind").GetString() == kind);

    private static string[] Strings(JsonElement array) =>
        array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void Data_model_reports_configuration_version_status_and_roots()
    {
        var data = Data("data-model.xml");
        var config = data.GetProperty("configuration");

        Assert.Equal("data-model.xml", data.GetProperty("file").GetString());
        // GUIDs are upper case, whatever case the file uses.
        Assert.Equal("{A1000000-0000-4000-8000-000000000001}", config.GetProperty("id").GetString());
        Assert.Equal("Sample payment model", config.GetProperty("name").GetString());
        Assert.Equal("DataModel", config.GetProperty("kind").GetString());
        Assert.Equal(3, config.GetProperty("version").GetInt32());
        Assert.Equal("Shared", config.GetProperty("status").GetString());
        Assert.Equal("d365fo-er-cli tests", config.GetProperty("vendor").GetString());
        Assert.False(config.TryGetProperty("parent", out _));

        var model = Component(data, "DataModel");
        Assert.Equal(5, model.GetProperty("version").GetInt32());
        Assert.False(model.GetProperty("hasDelta").GetBoolean());
        Assert.Equal(["Payments", "Import"], Strings(model.GetProperty("roots")));
    }

    [Fact]
    public void Format_reports_parent_countries_file_types_and_mapping_link()
    {
        var data = Data("format.xml");
        var config = data.GetProperty("configuration");

        Assert.Equal("Format", config.GetProperty("kind").GetString());
        Assert.Equal("3.7", config.GetProperty("publicVersion").GetString());
        Assert.Equal("Completed", config.GetProperty("status").GetString());
        Assert.Equal(["GB", "IE"], Strings(config.GetProperty("countryRegionCodes")));
        Assert.Equal("{A1000000-0000-4000-8000-000000000001}", config.GetProperty("parent").GetProperty("id").GetString());
        Assert.Equal(3, config.GetProperty("parent").GetProperty("version").GetInt32());

        var format = Component(data, "Format");
        // A text file and a Word file (Excel elements with a .docx template) in one ZIP.
        Assert.Equal(["Text", "Word"], Strings(format.GetProperty("fileTypes")));
        Assert.False(format.GetProperty("import").GetBoolean());
        Assert.False(format.TryGetProperty("derivedFrom", out _));

        var mapping = Component(data, "FormatMapping");
        Assert.Equal(6, mapping.GetProperty("version").GetInt32());
        Assert.Equal(format.GetProperty("id").GetString(), mapping.GetProperty("format").GetProperty("id").GetString());
        Assert.Equal(4, mapping.GetProperty("format").GetProperty("version").GetInt32());
    }

    [Fact]
    public void Derived_format_reports_base_delta_import_and_ignores_delta_content()
    {
        var data = Data("derived-format.xml");
        Assert.Equal("Draft", data.GetProperty("configuration").GetProperty("status").GetString());

        // The sample spells the element 'ErFormatVersion', as a few real exports do.
        var format = Component(data, "Format");
        Assert.Equal("{B2000000-0000-4000-8000-000000000002}", format.GetProperty("derivedFrom").GetProperty("id").GetString());
        Assert.Equal(4, format.GetProperty("derivedFrom").GetProperty("version").GetInt32());
        Assert.True(format.GetProperty("hasDelta").GetBoolean());
        Assert.True(format.GetProperty("import").GetBoolean());
        // The Excel element inside the Delta is a change record, not an output.
        Assert.Equal(["XML", "JSON"], Strings(format.GetProperty("fileTypes")));
    }

    [Fact]
    public void Import_format_without_file_component_gets_file_type_from_root_elements()
    {
        var format = Component(Data("import-format.xml"), "Format");
        Assert.True(format.GetProperty("import").GetBoolean());
        Assert.Equal(["XML"], Strings(format.GetProperty("fileTypes")));
    }

    [Fact]
    public void Import_model_mapping_reports_model_link_and_direction()
    {
        var data = Data("import-mapping.xml");
        Assert.Equal("ModelMapping", data.GetProperty("configuration").GetProperty("kind").GetString());
        Assert.Equal("Discontinued", data.GetProperty("configuration").GetProperty("status").GetString());

        var mapping = Component(data, "ModelMapping");
        Assert.Equal("ToDestination", mapping.GetProperty("direction").GetString());
        var model = mapping.GetProperty("model");
        Assert.Equal("{A1000000-0000-4000-8000-000000000002}", model.GetProperty("id").GetString());
        Assert.Equal(5, model.GetProperty("version").GetInt32());
        Assert.Equal("Sample payment model", model.GetProperty("name").GetString());
        Assert.Equal("Import", model.GetProperty("root").GetString());
    }

    [Theory]
    [InlineData(new string[0], "MISSING_ARGUMENT")]
    [InlineData(new[] { "no-such-file.xml" }, "FILE_NOT_FOUND")]
    public void Bad_arguments_fail_with_error_code(string[] args, string code)
    {
        var json = Info(args);
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal(code, json.GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("not-er.xml", "NOT_ER_CONFIGURATION")]
    [InlineData("broken.xml", "INVALID_XML")]
    public void Bad_files_fail_with_error_code(string sample, string code)
    {
        var json = Info(Sample(sample));
        Assert.False(json.GetProperty("ok").GetBoolean());
        Assert.Equal(code, json.GetProperty("error").GetProperty("code").GetString());
        Assert.False(json.TryGetProperty("data", out _));
    }
}
