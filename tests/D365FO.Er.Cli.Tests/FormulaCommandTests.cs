using System.Text.Json;

namespace D365FO.Er.Cli.Tests;

/// <summary>Tests 'formula compile' and 'formula check'.</summary>
public sealed class FormulaCommandTests : IDisposable
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    /// <summary>
    /// Formulas with stored trees: three agree, one has text that was changed without its tree,
    /// one uses an unknown function. Written to a temp file, so that the index tests, which
    /// index the samples folder, do not see it.
    /// </summary>
    private const string FormulasXml = """
        <!-- Hand-made formulas with stored trees, for 'formula check' tests. No Microsoft content. -->
        <Bindings>
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000001}" ExpressionAsString="model.Lines.Amount">
            <Expression>
              <ERExpressionRealItemValue ItemPath="model/Lines/Amount" />
            </Expression>
          </ERFormatComponentPropertyBinding>
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000002}" ExpressionAsString="IF(model.Paid, &quot;Yes&quot;, &quot;No&quot;)">
            <Expression>
              <ERExpressionGenericIf>
                <Condition>
                  <ERExpressionBooleanItemValue ItemPath="model/Paid" />
                </Condition>
                <FalseValue>
                  <ERExpressionStringConstant Value="No" />
                </FalseValue>
                <TrueValue>
                  <ERExpressionStringConstant Value="Yes" />
                </TrueValue>
              </ERExpressionGenericIf>
            </Expression>
          </ERFormatComponentPropertyBinding>
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000003}" ExpressionAsString="NUMBERFORMAT(COUNT(model.Lines) + 1, &quot;0&quot;)">
            <Expression>
              <ERExpressionNumberFormat>
                <Format>
                  <ERExpressionStringConstant Value="0" />
                </Format>
                <Number>
                  <ERExpressionIntAdapter>
                    <Expression>
                      <ERExpressionNumericAdd>
                        <FirstAddend>
                          <ERExpressionListCount>
                            <Input>
                              <ERExpressionListItemValue ItemPath="model/Lines" />
                            </Input>
                          </ERExpressionListCount>
                        </FirstAddend>
                        <SecondAddend>
                          <ERExpressionIntConstant Value="1" />
                        </SecondAddend>
                      </ERExpressionNumericAdd>
                    </Expression>
                  </ERExpressionIntAdapter>
                </Number>
              </ERExpressionNumberFormat>
            </Expression>
          </ERFormatComponentPropertyBinding>
          <!-- The text was changed and the tree was not: 'formula check' reports it. -->
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000004}" ExpressionAsString="model.Name &amp; &quot;!&quot;">
            <Expression>
              <ERExpressionStringItemValue ItemPath="model/Name" />
            </Expression>
          </ERFormatComponentPropertyBinding>
          <ERDataContainerPathBinding Path="Total" ExpressionAsString="MYFUNCTION(1)">
            <Expression>
              <ERExpressionIntConstant Value="1" />
            </Expression>
          </ERDataContainerPathBinding>
          <!-- Validation rules are skipped. -->
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000005}" ExpressionAsString="Mapping validations" PropertyName="Validation">
            <Expression>
              <ERExpressionValidationConditions />
            </Expression>
          </ERFormatComponentPropertyBinding>
          <!-- No stored tree: not counted. -->
          <ERFormatComponentPropertyBinding Component="{c1000000-0000-4000-8000-000000000006}" ExpressionAsString="false" PropertyName="Enabled" />
        </Bindings>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "d365fo-er-tests", "formula", Guid.NewGuid().ToString("N"));
    private readonly CliContext _noIndex;
    private readonly string _formulas;

    public FormulaCommandTests()
    {
        Directory.CreateDirectory(_root);
        _noIndex = new CliContext(IndexPath: Path.Combine(_root, "no-index.sqlite"));
        _formulas = Path.Combine(_root, "formulas.xml");
        File.WriteAllText(_formulas, FormulasXml);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private JsonElement Run(params string[] args) => JsonDocument.Parse(CliApp.Run(args, _noIndex).ToJson()).RootElement;

    private JsonElement Ok(params string[] args)
    {
        var json = Run(args);
        Assert.True(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("data");
    }

    private string Fail(params string[] args)
    {
        var json = Run(args);
        Assert.False(json.GetProperty("ok").GetBoolean(), json.ToString());
        return json.GetProperty("error").GetProperty("code").GetString()!;
    }

    [Fact]
    public void Compile_types_paths_from_the_data_model()
    {
        var data = Ok("formula", "compile", "NUMBERFORMAT(SUMIF(\"Amount\", \"Status\", \"Open\") + FIRSTORNULL(model.Lines).Amount, \"0.00\")",
            "--model", Sample("data-model.xml"), "--root", "Payments");

        Assert.Equal("String", data.GetProperty("type").GetString());
        var expression = data.GetProperty("expression").GetString()!;
        Assert.StartsWith("<Expression>", expression);
        Assert.Contains("<ERExpressionRealAdapter>", expression);
        Assert.Contains("ItemPath=\"model/Lines\"", expression);
    }

    [Fact]
    public void Compile_takes_path_types_from_a_json_file()
    {
        var types = Path.Combine(_root, "types.json");
        File.WriteAllText(types, """{ "Tables/CustTable": "list", "Tables/CustTable/AccountNum": "string" }""");

        var data = Ok("formula", "compile", "FIRSTORNULL(Tables.CustTable).AccountNum", "--types", types, "--target", "string");

        Assert.Contains("<ERExpressionStringAdapter>", data.GetProperty("expression").GetString());
    }

    [Fact]
    public void Compile_reports_the_problem_and_its_position()
    {
        var json = Run("formula", "compile", "model.Nope", "--model", Sample("data-model.xml"), "--root", "Payments");

        Assert.Equal("UNKNOWN_PATH", json.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("position 0", json.GetProperty("error").GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("formula")]
    [InlineData("formula", "compile")]
    [InlineData("formula", "run", "x")]
    public void A_missing_subcommand_or_argument_is_refused(params string[] args) => Assert.Equal("MISSING_ARGUMENT", Fail(args));

    [Fact]
    public void A_wrong_target_or_types_file_is_refused()
    {
        Assert.Equal("INVALID_ARGUMENT", Fail("formula", "compile", "1", "--target", "text"));
        var types = Path.Combine(_root, "bad.json");
        File.WriteAllText(types, """{ "x": "number" }""");
        Assert.Equal("INVALID_TYPES", Fail("formula", "compile", "1", "--types", types));
        Assert.Equal("FILE_NOT_FOUND", Fail("formula", "compile", "1", "--types", Path.Combine(_root, "none.json")));
    }

    [Fact]
    public void Check_finds_formulas_whose_text_and_tree_do_not_agree()
    {
        var data = Ok("formula", "check", _formulas);

        Assert.Equal(5, data.GetProperty("formulas").GetInt32());
        Assert.Equal(3, data.GetProperty("same").GetInt32());
        Assert.Equal(2, data.GetProperty("different").GetInt32());
        Assert.Equal(1, data.GetProperty("skipped").GetInt32());

        var issues = data.GetProperty("issues").EnumerateArray().ToList();
        var stale = issues.Single(i => i.GetProperty("code").GetString() == "DIFFERENT");
        Assert.Equal("model.Name & \"!\"", stale.GetProperty("text").GetString());
        Assert.Contains("Component={c1000000-0000-4000-8000-000000000004}", stale.GetProperty("holder").GetString());
        Assert.Contains("compiled: StringConcatenate", stale.GetProperty("detail").GetString());
        Assert.Contains(issues, i => i.GetProperty("code").GetString() == "UNKNOWN_FUNCTION"
                                     && i.GetProperty("holder").GetString() == "ERDataContainerPathBinding Path=Total");
    }

    [Fact]
    public void Check_limits_the_issues_it_lists()
    {
        var data = Ok("formula", "check", _formulas, "--max-issues", "1");

        Assert.Equal(2, data.GetProperty("different").GetInt32());
        Assert.Single(data.GetProperty("issues").EnumerateArray());
        Assert.True(data.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public void Check_refuses_a_missing_or_broken_file()
    {
        Assert.Equal("FILE_NOT_FOUND", Fail("formula", "check", Path.Combine(_root, "none.xml")));
        Assert.Equal("INVALID_XML", Fail("formula", "check", Sample("broken.xml")));
    }
}
