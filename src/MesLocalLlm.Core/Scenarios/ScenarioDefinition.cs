using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Scenarios;

public static class ScenarioOperations
{
    public const string Required = "required";
    public const string EqualsOp = "equals";
    public const string DifferenceMax = "difference_max";
    public const string RangeTolerance = "range_tolerance";
    public const string GroupedSumEquals = "grouped_sum_equals";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        Required,
        EqualsOp,
        DifferenceMax,
        RangeTolerance,
        GroupedSumEquals
    };
}

public static class ScenarioFieldTypes
{
    public const string String = "string";
    public const string Decimal = "decimal";
    public const string CurrencyAmount = "currency_amount";
    public const string Date = "date";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        String,
        Decimal,
        CurrencyAmount,
        Date
    };
}

public sealed record ScenarioDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Version { get; init; } = "v1";
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string MaxEgressPolicy { get; init; } = nameof(DataEgressPolicy.LocalOnly);
    public string? OptionalLocalModel { get; init; }
    public string? ExtractionGuidance { get; init; }
    public List<ScenarioRoleDefinition> Roles { get; init; } = [];
    public List<ScenarioFieldDefinition> Fields { get; init; } = [];
    public List<ScenarioRuleDefinition> Rules { get; init; } = [];

    public DataEgressPolicy ParsedMaxEgressPolicy =>
        Enum.TryParse<DataEgressPolicy>(MaxEgressPolicy, ignoreCase: true, out var policy) && Enum.IsDefined(policy)
            ? policy
            : DataEgressPolicy.LocalOnly;
}

public sealed record ScenarioRoleDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int MinCount { get; init; } = 1;
    public int MaxCount { get; init; } = 1;
    public bool RepeatingRows { get; init; }
}

public sealed record ScenarioFieldDefinition
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string DataType { get; init; } = ScenarioFieldTypes.String;
    public bool Repeating { get; init; }
    public bool Required { get; init; }
    public bool ShowInTable { get; init; } = true;
    public List<string> Aliases { get; init; } = [];
}

public sealed record ScenarioRuleDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Operation { get; init; } = string.Empty;
    public string? Description { get; init; }

    // required / range_tolerance
    public string? Role { get; init; }
    public string? FieldKey { get; init; }

    // equals / difference_max
    public string? LeftRole { get; init; }
    public string? LeftFieldKey { get; init; }
    public string? RightRole { get; init; }
    public string? RightFieldKey { get; init; }
    public bool RequireSameCurrency { get; init; }
    public bool RequireSameUnit { get; init; }

    // range_tolerance (per repeating row)
    public string? NominalFieldKey { get; init; }
    public string? ToleranceFieldKey { get; init; }
    public string? MeasuredFieldKey { get; init; }
    public string? UnitFieldKey { get; init; }
    public string? RowLabelFieldKey { get; init; }
    public bool RequireKnownUnit { get; init; } = true;

    // grouped_sum_equals (multi-document grouped delivery/item reconciliation)
    public string? ExpectedRole { get; init; }
    public string? ExpectedGroupFieldKey { get; init; }
    public string? ExpectedItemFieldKey { get; init; }
    public string? ExpectedQuantityFieldKey { get; init; }
    public string? ExpectedUnitFieldKey { get; init; }
    public string? ActualRole { get; init; }
    public string? ActualGroupFieldKey { get; init; }
    public string? ActualItemFieldKey { get; init; }
    public string? ActualQuantityFieldKey { get; init; }
    public string? ActualUnitFieldKey { get; init; }
    public string? ReceiptIdFieldKey { get; init; }
}

public sealed record ScenarioValidationResult(bool IsValid, IReadOnlyList<string> Errors);

public sealed record ScenarioLoadError(string FilePath, IReadOnlyList<string> Errors);

public interface IScenarioRegistry
{
    IReadOnlyList<ScenarioDefinition> GetActiveScenarios();
    ScenarioDefinition? GetScenario(string id, string? version = null);
    IReadOnlyList<ScenarioLoadError> GetLoadErrors();
}
