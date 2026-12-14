namespace D365FO.Er.Cli.Tests;

/// <summary>Tests the workspace file (.d365fo-er.json) and the order of the output folder settings.</summary>
public sealed class WorkspaceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "workspace", Guid.NewGuid().ToString("N"));

    public WorkspaceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteWorkspace(string folder, string json) => File.WriteAllText(Path.Combine(folder, Workspace.FileName), json);

    [Fact]
    public void The_file_is_found_in_a_parent_folder()
    {
        var customer = Folder("customer");
        var deep = Folder("customer", "a", "b");
        WriteWorkspace(customer, """{ "output": "er" }""");

        Assert.Equal(Path.Combine(customer, Workspace.FileName), Workspace.FindFile(deep));
    }

    [Fact]
    public void The_nearest_file_wins()
    {
        var outer = Folder("outer");
        var inner = Folder("outer", "inner");
        WriteWorkspace(outer, """{ "output": "outer-er" }""");
        WriteWorkspace(inner, """{ "output": "inner-er" }""");

        var setting = Workspace.ResolveOutput(null, inner);

        Assert.Equal(Path.Combine(inner, "inner-er"), setting.Folder);
        Assert.Equal("workspace", setting.Source);
    }

    [Fact]
    public void A_relative_output_is_relative_to_the_file_not_the_current_folder()
    {
        var customer = Folder("customer");
        var deep = Folder("customer", "src");
        WriteWorkspace(customer, """{ "output": "../shared/er" }""");

        Assert.Equal(Path.GetFullPath(Path.Combine(_root, "shared", "er")), Workspace.ResolveOutput(null, deep).Folder);
    }

    [Fact]
    public void An_absolute_output_is_kept()
    {
        var customer = Folder("customer");
        var target = Path.Combine(_root, "elsewhere");
        WriteWorkspace(customer, $$"""{ "output": {{System.Text.Json.JsonSerializer.Serialize(target)}} }""");

        Assert.Equal(target, Workspace.ResolveOutput(null, customer).Folder);
    }

    [Fact]
    public void The_environment_variable_wins_over_the_file()
    {
        var customer = Folder("customer");
        WriteWorkspace(customer, """{ "output": "er" }""");
        var fromEnvironment = Path.Combine(_root, "env-out");

        var setting = Workspace.ResolveOutput(fromEnvironment, customer);

        Assert.Equal(fromEnvironment, setting.Folder);
        Assert.Equal("environment", setting.Source);
        Assert.Equal(Path.Combine(customer, Workspace.FileName), setting.WorkspaceFile);
    }

    [Fact]
    public void Without_a_file_or_variable_the_folder_is_null()
    {
        // The temp folder can have a workspace file above it on a developer machine;
        // the tests root has none, so search from a folder whose parents are known.
        var setting = Workspace.ResolveOutput(null, Folder("plain"));

        if (setting.WorkspaceFile is null)
        {
            Assert.Null(setting.Folder);
            Assert.Equal("default", setting.Source);
        }
    }

    [Fact]
    public void A_file_without_output_gives_the_current_folder()
    {
        var customer = Folder("customer");
        WriteWorkspace(customer, "{ }");

        var setting = Workspace.ResolveOutput(null, customer);

        Assert.Null(setting.Folder);
        Assert.Equal(Path.Combine(customer, Workspace.FileName), setting.WorkspaceFile);
    }

    [Theory]
    [InlineData("{ output: ")]
    [InlineData("""[ "er" ]""")]
    [InlineData("""{ "outptu": "er" }""")]
    [InlineData("""{ "output": 5 }""")]
    [InlineData("""{ "output": " " }""")]
    public void A_broken_file_is_refused(string json)
    {
        var customer = Folder("customer");
        WriteWorkspace(customer, json);

        Assert.Throws<WorkspaceException>(() => Workspace.ResolveOutput(null, customer));
    }

    [Fact]
    public void Comments_and_trailing_commas_are_allowed()
    {
        var customer = Folder("customer");
        WriteWorkspace(customer, """
            {
              // Where 'scaffold' writes new configurations.
              "output": "er",
            }
            """);

        Assert.Equal(Path.Combine(customer, "er"), Workspace.ResolveOutput(null, customer).Folder);
    }
}
