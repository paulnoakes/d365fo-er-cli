using System.Xml.Linq;
using D365FO.Er.Cli.Formulas;

namespace D365FO.Er.Cli.Tests;

/// <summary>
/// Tests the formula compiler: formula text → the expression tree that ER stores. The
/// expected trees follow the rules found in Microsoft's configurations (docs/er-xml/formulas.md),
/// written here in the short form of <see cref="FormulaChecker.Canonical"/>: one node or slot
/// a line, "ERExpression" left out, two spaces a level.
/// </summary>
public sealed class FormulaCompilerTests
{
    private static readonly Dictionary<string, ErType> Types = new()
    {
        ["model"] = ErType.Record,
        ["model/Name"] = ErType.String,
        ["model/Paid"] = ErType.Boolean,
        ["model/Date"] = ErType.Date,
        ["model/Total"] = ErType.Real,
        ["model/Status"] = ErType.Enum,
        ["model/Lines"] = ErType.RecordList,
        ["model/Lines/Amount"] = ErType.Real,
        ["model/Lines/Qty"] = ErType.Integer,
        ["model/Lines/RecId"] = ErType.Int64,
        ["model/Lines/ItemId"] = ErType.String,
        ["Enums/Status/Open"] = ErType.Enum,
        ["$Header"] = ErType.Record,
        ["$Header/Total"] = ErType.Real,
        ["Country\\/region/Name"] = ErType.String, // keys are ItemPath text: a '/' in a name is written as a backslash and '/'.
    };

    private static readonly Dictionary<string, ErType> Calls = new() { ["Tax/calc"] = ErType.Real };

    private static CompiledFormula Compile(string text, SlotType? target = null, IReadOnlyList<string>? at = null) =>
        new FormulaCompiler(new DictionaryTypeResolver(Types, Calls), at).Compile(text, target);

    private static string Tree(string text, SlotType? target = null, IReadOnlyList<string>? at = null) =>
        FormulaChecker.Canonical(Compile(text, target, at).Node);

    /// <summary>Joins lines into the canonical form.</summary>
    private static string Lines(params string[] lines) => string.Join("", lines.Select(l => l + "\n"));

    private static FormulaException Fails(string text) => Assert.Throws<FormulaException>(() => Compile(text));

    [Fact]
    public void A_path_is_one_typed_node()
    {
        Assert.Equal(Lines("RealItemValue ItemPath=\"model/Lines/Amount\""), Tree("model.Lines.Amount"));
        Assert.Equal(ErType.Real, Compile("model.Lines.Amount").Type);
        Assert.Equal(Lines("ListItemValue ItemPath=\"model/Lines\""), Tree("model.'Lines'"));
    }

    [Fact]
    public void A_slash_in_a_name_is_escaped_in_the_item_path()
    {
        Assert.Equal(Lines("StringItemValue ItemPath=\"Country\\/region/Name\""), Tree("'Country/region'.Name"));
    }

    [Fact]
    public void Constants_leave_out_default_values()
    {
        Assert.Equal("ERExpressionStringConstant", Compile("\"\"").Node.ToString(SaveOptions.DisableFormatting).Split(' ', '/')[0].TrimStart('<'));
        Assert.Null(Compile("\"\"").Node.Attribute("Value"));
        Assert.Null(Compile("0").Node.Attribute("Value"));
        Assert.Null(Compile("false").Node.Attribute("Value"));
        Assert.Equal("1", Compile("TRUE").Node.Attribute("Value")!.Value);
        Assert.Equal(Lines("RealConstant Value=\"1.5\""), Tree("1.5"));
        Assert.Equal(Lines("Int64Constant Value=\"5000000000\""), Tree("5000000000"));
        Assert.Equal(Lines("StringConstant Value=\"say \"hi\"\""), Tree("\"say \"\"hi\"\"\""));
    }

    [Fact]
    public void A_label_holds_its_id_in_a_string_constant()
    {
        Assert.Equal(Lines("StringLabel", "  LabelId", "    StringConstant Value=\"GER_LABEL:Total\""), Tree("@\"GER_LABEL:Total\""));
    }

    [Fact]
    public void Slots_are_written_in_name_order_not_argument_order()
    {
        Assert.Equal(Lines(
            "GenericIf",
            "  Condition", "    BooleanItemValue ItemPath=\"model/Paid\"",
            "  FalseValue", "    StringConstant Value=\"No\"",
            "  TrueValue", "    StringConstant Value=\"Yes\""), Tree("IF(model.Paid, \"Yes\", \"No\")"));

        var names = Compile("REPLACE(model.Name, \"a\", \"b\", false)").Node.Elements().Select(e => e.Name.LocalName);
        Assert.Equal(["Input", "IsRegexp", "Pattern", "Replacement"], names);
    }

    [Fact]
    public void Variadic_functions_keep_argument_order()
    {
        Assert.Equal(Lines(
            "And", "  Contents.",
            "    BooleanItemValue ItemPath=\"model/Paid\"",
            "    StringNotEquals", "      FirstExpression", "        StringItemValue ItemPath=\"model/Name\"",
            "      SecondExpression", "        StringConstant"), Tree("AND(model.Paid, model.Name <> \"\")"));
    }

    [Fact]
    public void Comparisons_are_typed_by_their_operands()
    {
        Assert.StartsWith("StringEquals", Tree("model.Name = \"x\""));
        Assert.StartsWith("NumericGreater", Tree("model.Total > 0"));
        Assert.StartsWith("NumericLesserOrEqual", Tree("model.Total <= 0"));
        Assert.StartsWith("DateLessrOrEqual", Tree("model.Date <= TODAY()"));
        Assert.StartsWith("EnumEquals", Tree("model.Status = Enums.Status.Open"));
        Assert.StartsWith("BooleanNotEquals", Tree("model.Paid <> true"));
    }

    [Fact]
    public void Operators_follow_precedence_and_group_from_the_left()
    {
        Assert.Equal(Lines(
            "NumericAdd",
            "  FirstAddend", "    RealItemValue ItemPath=\"model/Total\"",
            "  SecondAddend", "    NumericMultiply",
            "      Multiplicand", "        RealItemValue ItemPath=\"$Header/Total\"",
            "      Multiplier", "        IntConstant Value=\"2\""), Tree("model.Total + '$Header'.Total * 2"));

        Assert.Equal(Lines(
            "NumericSubtract",
            "  Minuend", "    NumericSubtract",
            "      Minuend", "        IntConstant Value=\"10\"",
            "      Subtraend", "        IntConstant Value=\"2\"",
            "  Subtraend", "    IntConstant Value=\"3\""), Tree("10 - 2 - 3"));
    }

    [Fact]
    public void Ampersand_concatenates_two_values_at_a_time()
    {
        Assert.Equal(Lines(
            "StringConcatenate", "  Contents.",
            "    StringConcatenate", "      Contents.",
            "        StringItemValue ItemPath=\"model/Name\"",
            "        StringConstant Value=\" \"",
            "    StringConstant Value=\"!\""), Tree("model.Name & \" \" & \"!\""));
    }

    [Fact]
    public void A_sign_is_a_unary_node()
    {
        Assert.Equal(Lines("NumericUnarySubtract", "  Expression", "    IntConstant Value=\"1\""), Tree("-1"));
    }

    [Fact]
    public void A_field_of_a_function_result_is_a_relative_item_with_a_known_type()
    {
        // ER knows that Amount is Real, so it writes a RealAdapter, also next to a whole number.
        Assert.Equal(Lines(
            "NumericGreater",
            "  FirstExpression", "    RealAdapter", "      Expression",
            "        GenericRelativeItemValue RelativePath=\"Amount\"",
            "          DataContainer", "            ListFirstOrNull", "              List",
            "                ListItemValue ItemPath=\"model/Lines\"",
            "  SecondExpression", "    IntConstant"), Tree("FIRSTORNULL(model.Lines).Amount > 0"));

        Assert.Contains("Int64Adapter", Tree("FIRSTORNULL(WHERE(model.Lines, model.Lines.Qty > 1)).RecId <> 0"));
    }

    [Fact]
    public void A_run_time_value_gets_an_adapter_of_the_slot_type_when_its_type_is_not_known()
    {
        Assert.Equal(Lines(
            "StringLeft",
            "  Input", "    StringAdapter", "      Expression", "        GenericIf",
            "          Condition", "            BooleanItemValue ItemPath=\"model/Paid\"",
            "          FalseValue", "            StringConstant Value=\"N\"",
            "          TrueValue", "            StringConstant Value=\"Y\"",
            "  NumChars", "    IntConstant Value=\"1\""), Tree("LEFT(IF(model.Paid, \"Y\", \"N\"), 1)"));
    }

    [Fact]
    public void Format_arguments_are_strings_so_an_if_gets_a_string_adapter()
    {
        // As ER stores FORMAT("%1%2", model.Name, IF(...)): the IF is wrapped in a StringAdapter.
        var tree = Tree("FORMAT(\"%1%2\", model.Name, IF(model.Paid, \",\" & model.Name, \"\"))");
        Assert.Contains("StringAdapter\n", tree);
        Assert.Contains("GenericIf", tree);
        Assert.DoesNotContain("StringAdapter", Tree("FORMAT(\"%1\", model.Name)"));
        // A number is not a string: ER needs TEXT() around it.
        Fails("FORMAT(\"%1\", model.Total)");
        Assert.DoesNotContain("Adapter", Tree("FORMAT(\"%1\", TEXT(model.Total))"));
    }

    [Fact]
    public void The_result_of_arithmetic_gets_an_adapter_of_its_number_kind()
    {
        Assert.Contains("IntAdapter", Tree("NUMBERFORMAT(COUNT(model.Lines) + 1, \"0\")"));
        Assert.Contains("RealAdapter", Tree("NUMBERFORMAT(model.Total + 1, \"0.00\")"));
        // A division is a Real node: no adapter.
        Assert.DoesNotContain("Adapter", Tree("ROUND(model.Total / 3, 2)"));
    }

    [Fact]
    public void A_whole_number_constant_becomes_real_next_to_a_real_value_where_ER_does_so()
    {
        Assert.Contains("FalseValue\n    RealConstant", Tree("IF(model.Paid, model.Total, 0)"));
        Assert.Contains("FirstAddend\n    RealConstant", Tree("0 + model.Total"));
        Assert.Contains("SecondAddend\n    IntConstant Value=\"1\"", Tree("model.Total + 1"));
    }

    [Fact]
    public void A_method_call_is_a_generic_call_with_its_arguments()
    {
        Assert.Equal(Lines(
            "GenericCall ItemPath=\"Tax/calc\"", "  Contents.",
            "    RealItemValue ItemPath=\"model/Total\"",
            "    StringConstant Value=\"VAT\""), Tree("Tax.calc(model.Total, \"VAT\")"));

        // Its result type comes from the resolver.
        Assert.StartsWith("RealAdapter", Tree("Tax.calc(model.Total, \"VAT\")", SlotType.Real));
        Assert.Equal(Lines("GenericCall ItemPath=\"$Header/find()\""), Tree("'$Header'.'find()'()"));
    }

    [Fact]
    public void The_target_type_adapts_the_root()
    {
        Assert.StartsWith("StringAdapter", Tree("IF(model.Paid, \"Y\", \"N\")", SlotType.String));
        Assert.Equal(Lines("RealConstant"), Tree("0", SlotType.Real));
        Assert.Equal(Lines("IntConstant"), Tree("0"));
    }

    [Fact]
    public void Function_forms_are_chosen_by_argument_count_and_type()
    {
        Assert.StartsWith("DateFormat\n", Tree("DATEFORMAT(model.Date, \"yyyy\")"));
        Assert.StartsWith("DateFormatByCulture", Tree("DATEFORMAT(model.Date, \"yyyy\", \"en-us\")"));
        Assert.StartsWith("ListSplitString\n", Tree("SPLIT(model.Name, 3)"));
        Assert.StartsWith("ListSplitStringByDelimiter", Tree("SPLIT(model.Name, \";\")"));
        Assert.StartsWith("StringToInt", Tree("INTVALUE(model.Name)"));
        Assert.StartsWith("RealToInt", Tree("INTVALUE(model.Total)"));
        Assert.Equal("ERExpressionSTringLen", Compile("len(model.Name)").Node.Name.LocalName); // ER's own spelling
    }

    [Fact]
    public void SUMIF_takes_the_key_to_sum_first()
    {
        Assert.Equal(Lines(
            "RealSumIf",
            "  KeyName", "    StringConstant Value=\"Type\"",
            "  KeyValue", "    StringConstant Value=\"VAT\"",
            "  SumKeyName", "    StringConstant Value=\"Amount\""), Tree("SUMIF(\"Amount\", \"Type\", \"VAT\")"));
    }

    [Fact]
    public void At_stands_for_the_folder_of_the_calculated_field()
    {
        Assert.Equal(Lines("RealItemValue ItemPath=\"$Header/Total\""), Tree("@.Total", at: ["$Header"]));
        Assert.Equal("UNKNOWN_PATH", Fails("@.Total").Code);
    }

    [Fact]
    public void The_expression_element_holds_the_tree()
    {
        var expression = Compile("model.Name").Expression();
        Assert.Equal("Expression", expression.Name.LocalName);
        Assert.Equal("ERExpressionStringItemValue", expression.Elements().Single().Name.LocalName);
    }

    [Theory]
    [InlineData("model.Nope", "UNKNOWN_PATH")]
    [InlineData("NOSUCH(1)", "UNKNOWN_FUNCTION")]
    [InlineData("LEFT(model.Name)", "WRONG_ARGUMENTS")]
    [InlineData("LEFT(model.Lines, 1)", "TYPE_MISMATCH")]
    [InlineData("model.Paid > model.Lines", "TYPE_MISMATCH")]
    [InlineData("model.Lines = model.Lines", "CANNOT_COMPARE")]
    [InlineData("IF(model.Paid, 1", "SYNTAX_ERROR")]
    [InlineData("\"open", "SYNTAX_ERROR")]
    [InlineData("model.Name ? 1", "SYNTAX_ERROR")]
    public void Errors_have_codes(string text, string code)
    {
        Assert.Equal(code, Fails(text).Code);
    }

    [Fact]
    public void A_syntax_error_gives_its_position()
    {
        var ex = Fails("IF(model.Paid,, 1)");
        Assert.Equal(14, ex.Position);
    }
}
