namespace D365FO.Er.Cli.Formulas;

/// <summary>What a slot of a node takes.</summary>
public enum SlotType
{
    /// <summary>Any value, as it is (no adapter).</summary>
    Any,
    Boolean,
    String,
    Real,
    Integer,
    Int64,

    /// <summary>Any number, as it is; a run-time value gets a RealAdapter.</summary>
    Numeric,

    /// <summary>Any number, as it is; a run-time value gets an IntAdapter (compared with an Integer).</summary>
    IntegerOrNumber,

    /// <summary>Any number, as it is; a run-time value gets an Int64Adapter (compared with an Int64).</summary>
    Int64OrNumber,
    Date,
    DateTime,
    Enum,
    Guid,
    Record,
    List,
    Container,
}

/// <summary>A slot of a node: the XML element name and what it takes.</summary>
public sealed record Slot(string Name, SlotType Type);

/// <summary>
/// One form of an ER function: the node it writes, its slots in argument order, and the
/// type of its result. Variadic forms write their arguments as a list ("Contents.") of
/// <see cref="ListType"/>.
/// </summary>
public sealed record FunctionForm(string Name, string Node, ErType Result, IReadOnlyList<Slot> Slots, SlotType? ListType = null)
{
    public bool Variadic => ListType is not null;
}

/// <summary>
/// The ER functions that the compiler knows, from the engine's node types and Microsoft's
/// configurations (docs/er-xml/formulas.md). Node names are without the "ERExpression"
/// prefix. A function can have more than one form, chosen by the number and the types of
/// its arguments.
/// </summary>
public static class Functions
{
    private static FunctionForm F(string name, string node, ErType result, params (string Slot, SlotType Type)[] slots) =>
        new(name, node, result, slots.Select(s => new Slot(s.Slot, s.Type)).ToList());

    private static FunctionForm V(string name, string node, ErType result, SlotType listType) =>
        new(name, node, result, [], listType);

    private const SlotType A = SlotType.Any, B = SlotType.Boolean, S = SlotType.String, R = SlotType.Real, I = SlotType.Integer,
        I64 = SlotType.Int64, N = SlotType.Numeric, D = SlotType.Date, DT = SlotType.DateTime, E = SlotType.Enum,
        G = SlotType.Guid, Rec = SlotType.Record, L = SlotType.List;

    public static readonly IReadOnlyList<FunctionForm> All =
    [
        // Logical
        F("IF", "GenericIf", ErType.Any, ("Condition", B), ("TrueValue", A), ("FalseValue", A)),
        V("CASE", "GenericCase", ErType.Any, A),
        V("AND", "And", ErType.Boolean, B),
        V("OR", "Or", ErType.Boolean, B),
        F("NOT", "Not", ErType.Boolean, ("Input", B)),

        // Lists
        F("FIRSTORNULL", "ListFirstOrNull", ErType.Record, ("List", L)),
        F("FIRST", "ListFirst", ErType.Record, ("List", L)),
        F("FILTER", "ListFilter", ErType.RecordList, ("List", L), ("Condition", B)),
        F("WHERE", "ListWhere", ErType.RecordList, ("List", L), ("Condition", B)),
        F("ISEMPTY", "ListIsEmpty", ErType.Boolean, ("Input", L)),
        F("COUNT", "ListCount", ErType.Integer, ("Input", L)),
        F("EMPTYLIST", "ListEmpty", ErType.RecordList, ("Input", A)),
        F("ENUMERATE", "ListCounter", ErType.RecordList, ("Input", L)),
        F("ALLITEMS", "ListAllItems", ErType.RecordList, ("Path", A)),
        F("ALLITEMSQUERY", "ListAllItemsQuery", ErType.RecordList, ("Path", A)),
        V("LIST", "ListConstructor", ErType.RecordList, A),
        V("LISTJOIN", "ListJoin", ErType.Any, L),
        V("ORDERBY", "ListOrderBy", ErType.RecordList, A),
        F("REVERSE", "ListReverse", ErType.RecordList, ("List", L)),
        F("LISTOFFIRSTITEM", "ListFirstList", ErType.RecordList, ("List", L)),
        F("INDEX", "ListIndex", ErType.Record, ("List", L), ("Index", N)),
        F("SPLIT", "ListSplitString", ErType.RecordList, ("String", S), ("Length", I)),
        F("SPLIT", "ListSplitStringByDelimiter", ErType.RecordList, ("String", S), ("Delimiter", S)),
        F("SPLITLIST", "ListSplitByLinesNumber", ErType.RecordList, ("List", L), ("Length", I)),
        F("SPLITLIST", "ListSplitByLinesNumberLazy", ErType.RecordList, ("List", L), ("Length", I), ("UseLazyEnumeration", B)),
        F("SPLITLISTBYLIMIT", "ListSplitByLimit", ErType.RecordList, ("List", L), ("Limit", N), ("Step", A)),
        F("STRINGJOIN", "ListStringJoin", ErType.String, ("List", L), ("Item", A), ("Delimiter", S)),
        F("LISTDISTINCT", "ListDistinct", ErType.RecordList, ("List", L), ("KeySelector", A)),
        F("REPEAT", "ListRepeat", ErType.RecordList, ("ItemToRepeat", A), ("RepetitionsNumber", I)),
        F("EMPTYRECORD", "EmptyRecord", ErType.Record, ("DataContainer", A)),
        F("NULLCONTAINER", "DataContainerNull", ErType.Record, ("DataContainer", A)),
        V("COLLECTEDLIST", "ListCollectedList", ErType.RecordList, S),
        F("VALUEIN", "BooleanValueIn", ErType.Boolean, ("Value", A), ("List", L), ("ListItemExpression", A)),
        F("VALUEINLARGE", "BooleanValueInLarge", ErType.Boolean, ("Value", A), ("List", L), ("ListItemExpression", A)),
        F("SUMIF", "RealSumIf", ErType.Real, ("SumKeyName", S), ("KeyName", S), ("KeyValue", S)),
        V("SUMIFS", "RealSumIfs", ErType.Real, S),
        F("COUNTIF", "IntCountIf", ErType.Integer, ("KeyName", S), ("KeyValue", S)),
        V("COUNTIFS", "IntCountIfs", ErType.Integer, S),
        F("LISTOFFIELDS", "ListOfFields", ErType.RecordList, ("Path", A)),
        F("LISTOFFIELDS", "ListOfFieldsByLanguage", ErType.RecordList, ("Path", A), ("Language", S)),
        F("GETENUMVALUEBYNAME", "GetEnumValueByName", ErType.Enum, ("Name", A), ("Value", S)),

        // Text
        F("LEFT", "StringLeft", ErType.String, ("Input", S), ("NumChars", I)),
        F("RIGHT", "StringRight", ErType.String, ("Input", S), ("NumChars", I)),
        F("MID", "StringMid", ErType.String, ("Input", S), ("StartNum", I), ("NumChars", I)),
        F("LEN", "STringLen", ErType.Integer, ("Input", S)),
        F("UPPER", "StringUppercase", ErType.String, ("Input", S)),
        F("LOWER", "StringLowercase", ErType.String, ("Input", S)),
        F("TRIM", "StringTrim", ErType.String, ("Input", S)),
        F("TEXT", "StringToString", ErType.String, ("Input", A)),
        F("REPLACE", "StringReplace", ErType.String, ("Input", S), ("Pattern", S), ("Replacement", S), ("IsRegexp", B)),
        F("TRANSLATE", "StringTranslate", ErType.String, ("Input", S), ("Pattern", S), ("Replacement", S)),
        F("PADLEFT", "StringPadLeft", ErType.String, ("Input", S), ("Length", I), ("Padding", S)),
        F("CHAR", "StringChar", ErType.String, ("Input", I)),
        V("CONCATENATE", "StringConcatenate", ErType.String, S),
        V("FORMAT", "StringFormat", ErType.String, A),
        F("CONTAINS", "BooleanContains", ErType.Boolean, ("Input", S), ("SearchString", S)),
        F("STARTSWITH", "BooleanStartsWith", ErType.Boolean, ("Input", S), ("SearchString", S)),
        F("ENDSWITH", "BooleanEndsWith", ErType.Boolean, ("Input", S), ("SearchString", S)),
        F("JSONVALUE", "StringJsonValue", ErType.String, ("Input", S), ("Path", S)),
        F("GETLABELTEXT", "LabelLocalize", ErType.String, ("LabelId", S), ("LanguageId", S)),
        F("NUMBERFORMAT", "NumberFormat", ErType.String, ("Number", R), ("Format", S)),
        F("NUMBERFORMAT", "NumberFormatByCulture", ErType.String, ("Number", R), ("Format", S), ("Culture", S)),
        F("FORMATELEMENTNAME", "StringFormatElementName", ErType.String),
        F("GETCURRENTCOMPANY", "GetCurrentCompany", ErType.String),
        F("QRCODE", "QRCode", ErType.Container, ("Input", S)),

        // Dates and times
        F("TODAY", "DateToday", ErType.Date),
        F("SESSIONTODAY", "DateSessionToday", ErType.Date),
        F("NULLDATE", "DateNull", ErType.Date),
        F("NOW", "DateTimeNow", ErType.DateTime),
        F("SESSIONNOW", "DateTimeSessionNow", ErType.DateTime),
        F("NULLDATETIME", "DateTimeNull", ErType.DateTime),
        F("DATEFORMAT", "DateFormat", ErType.String, ("Date", D), ("Format", S)),
        F("DATEFORMAT", "DateFormatByCulture", ErType.String, ("Date", D), ("Format", S), ("Culture", S)),
        F("DATETIMEFORMAT", "DateTimeFormat", ErType.String, ("DateTime", DT), ("Format", S)),
        F("DATETIMEFORMAT", "DateTimeFormatByCulture", ErType.String, ("DateTime", DT), ("Format", S), ("Culture", S)),
        F("DATEVALUE", "DateValue", ErType.Date, ("String", S), ("Format", S)),
        F("DATEVALUE", "DateValueByCulture", ErType.Date, ("String", S), ("Format", S), ("Culture", S)),
        F("DATETIMEVALUE", "DateTimeValue", ErType.DateTime, ("Str", S), ("Format", S)),
        F("DATETIMEVALUE", "DateTimeValueByCulture", ErType.DateTime, ("Str", S), ("Format", S), ("Culture", S)),
        F("ADDDAYS", "DateTimeAddDays", ErType.DateTime, ("DateTime", DT), ("Days", I)),
        F("DAYS", "DateDays", ErType.Integer, ("EndDateExpression", D), ("StartDateExpression", D)),
        F("DATETODATETIME", "DateToDateTime", ErType.DateTime, ("DateExpression", D)),
        F("DAYOFYEAR", "IntDayOfYr", ErType.Integer, ("DateExpression", D)),
        F("WEEKNUM", "IntWeekNumByCulture", ErType.Integer, ("DateExpression", D), ("LocaleExpression", S)),
        F("CHANGETIMEZONE", "DateTimeChangeTimeZone", ErType.DateTime, ("Input", DT), ("From", S), ("To", S)),

        // Numbers
        F("ABS", "RealAbs", ErType.Real, ("Input", R)),
        F("ROUND", "RealRound", ErType.Real, ("Number", R), ("Decimals", I)),
        F("ROUNDDOWN", "RealRoundDown", ErType.Real, ("Number", R), ("Decimals", I)),
        F("ROUNDUP", "RealRoundUp", ErType.Real, ("Number", R), ("Decimals", I)),
        F("ROUNDAMOUNT", "RealRoundAmount", ErType.Real, ("Number", R), ("Decimals", R), ("RoundType", E)),
        F("POWER", "RealPower", ErType.Real, ("Number", R), ("Power", R)),
        F("INTVALUE", "StringToInt", ErType.Integer, ("Input", S)),
        F("INTVALUE", "RealToInt", ErType.Integer, ("Input", R)),
        F("INT64VALUE", "StringToInt64", ErType.Int64, ("Input", S)),
        F("INT64VALUE", "RealToInt64", ErType.Int64, ("Input", R)),
        F("NUMSEQVALUE", "NumberSequenceValueByRecId", ErType.String, ("Input", I64)),
        F("NUMSEQVALUE", "NumberSequenceValue", ErType.String, ("Input", S)),
        F("VALUE", "RealValue", ErType.Real, ("Input", S)),
        F("VALUE", "EnumValue", ErType.Integer, ("Input", E)),
        F("NUMBERVALUE", "RealValueSeparatorsSet", ErType.Real, ("Input", S), ("DecimalSeparator", S), ("GroupSeparator", S)),
        F("TABLENAME2ID", "TableName2Id", ErType.Integer, ("TableName", S)),
        F("CONVERTCURRENCY", "ConvertCurrency", ErType.Real, ("Amount", R), ("CurrencyFrom", S), ("CurrencyTo", S), ("Date", D), ("Company", S)),

        // Fixed assets
        F("FA_SUM", "FASum", ErType.Real, ("FixedAssetNumber", S), ("ValueModel", S), ("FromDate", D), ("ToDate", D)),
        F("FA_BALANCE", "FABalance", ErType.Real, ("FixedAssetNumber", S), ("ValueModel", S), ("ReportingYear", A), ("ReportingDate", D)),

        // Guids
        F("GUIDVALUE", "GuidValue", ErType.Guid, ("Input", S)),
        F("NEWGUID", "GuidNew", ErType.Guid),
    ];

    private static readonly ILookup<string, FunctionForm> ByName = All.ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);

    public static bool IsFunction(string name) => ByName.Contains(name);

    public static IEnumerable<FunctionForm> Forms(string name) => ByName[name];
}
