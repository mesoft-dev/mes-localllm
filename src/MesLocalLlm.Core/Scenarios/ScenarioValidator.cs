using MesLocalLlm.Core.Enums;

namespace MesLocalLlm.Core.Scenarios;

/// <summary>
/// Validates declarative scenario definitions before activation.
/// Rejects unknown roles, unknown fields, invalid data types, and unknown rule operations.
/// </summary>
public static class ScenarioValidator
{
    public static ScenarioValidationResult Validate(ScenarioDefinition? scenario)
    {
        if (scenario is null)
        {
            return new ScenarioValidationResult(false, ["Scenario definition is null."]);
        }

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(scenario.Id))
        {
            errors.Add("Scenario 'id' is required.");
        }

        if (string.IsNullOrWhiteSpace(scenario.Version))
        {
            errors.Add("Scenario 'version' is required.");
        }

        if (string.IsNullOrWhiteSpace(scenario.Name))
        {
            errors.Add("Scenario 'name' is required.");
        }

        if (!Enum.TryParse<DataEgressPolicy>(scenario.MaxEgressPolicy, ignoreCase: true, out var parsedPolicy) ||
            !Enum.IsDefined(parsedPolicy) ||
            int.TryParse(scenario.MaxEgressPolicy, out _))
        {
            errors.Add($"Invalid 'maxEgressPolicy': '{scenario.MaxEgressPolicy}'.");
        }

        if (scenario.Roles.Count == 0)
        {
            errors.Add("Scenario must define at least one document role.");
        }

        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in scenario.Roles)
        {
            if (string.IsNullOrWhiteSpace(role.Id))
            {
                errors.Add("Role 'id' is required.");
                continue;
            }

            if (!roles.Add(role.Id))
            {
                errors.Add($"Duplicate role id '{role.Id}'.");
            }

            if (role.MinCount < 0 || role.MaxCount < 1 || role.MaxCount < role.MinCount)
            {
                errors.Add($"Role '{role.Id}' has invalid min/max count ({role.MinCount}..{role.MaxCount}).");
            }
        }

        if (scenario.Fields.Count == 0)
        {
            errors.Add("Scenario must define at least one field.");
        }

        var fieldsByRoleAndKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in scenario.Fields)
        {
            if (string.IsNullOrWhiteSpace(field.Key))
            {
                errors.Add("Field 'key' is required.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(field.Role) || !roles.Contains(field.Role))
            {
                errors.Add($"Field '{field.Key}' references unknown role '{field.Role}'.");
            }

            if (!ScenarioFieldTypes.All.Contains(field.DataType))
            {
                errors.Add($"Field '{field.Key}' has unknown dataType '{field.DataType}'.");
            }

            var compositeKey = $"{field.Role}:{field.Key}";
            if (!fieldsByRoleAndKey.Add(compositeKey))
            {
                errors.Add($"Duplicate field '{field.Key}' in role '{field.Role}'.");
            }
        }

        var ruleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in scenario.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                errors.Add("Rule 'id' is required.");
                continue;
            }

            if (!ruleIds.Add(rule.Id))
            {
                errors.Add($"Duplicate rule id '{rule.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(rule.Operation) || !ScenarioOperations.All.Contains(rule.Operation))
            {
                errors.Add($"Rule '{rule.Id}' uses unknown operation '{rule.Operation}'.");
                continue;
            }

            ValidateRuleReferences(rule, roles, fieldsByRoleAndKey, errors);
        }

        return new ScenarioValidationResult(errors.Count == 0, errors);
    }

    private static void ValidateRuleReferences(
        ScenarioRuleDefinition rule,
        HashSet<string> roles,
        HashSet<string> fields,
        List<string> errors)
    {
        void RequireField(string? role, string? fieldKey, string label)
        {
            if (string.IsNullOrWhiteSpace(role) || !roles.Contains(role))
            {
                errors.Add($"Rule '{rule.Id}' references unknown {label} role '{role}'.");
                return;
            }

            if (string.IsNullOrWhiteSpace(fieldKey) || !fields.Contains($"{role}:{fieldKey}"))
            {
                errors.Add($"Rule '{rule.Id}' references unknown {label} field '{role}:{fieldKey}'.");
            }
        }

        switch (rule.Operation.ToLowerInvariant())
        {
            case ScenarioOperations.Required:
                RequireField(rule.Role, rule.FieldKey, "target");
                break;

            case ScenarioOperations.EqualsOp:
            case ScenarioOperations.DifferenceMax:
                RequireField(rule.LeftRole, rule.LeftFieldKey, "left");
                RequireField(rule.RightRole, rule.RightFieldKey, "right");
                break;

            case ScenarioOperations.RangeTolerance:
                RequireField(rule.Role, rule.NominalFieldKey, "nominal");
                RequireField(rule.Role, rule.ToleranceFieldKey, "tolerance");
                RequireField(rule.Role, rule.MeasuredFieldKey, "measured");
                if (!string.IsNullOrWhiteSpace(rule.UnitFieldKey))
                {
                    RequireField(rule.Role, rule.UnitFieldKey, "unit");
                }
                if (!string.IsNullOrWhiteSpace(rule.RowLabelFieldKey))
                {
                    RequireField(rule.Role, rule.RowLabelFieldKey, "rowLabel");
                }
                break;

            case ScenarioOperations.GroupedSumEquals:
                RequireField(rule.ExpectedRole, rule.ExpectedGroupFieldKey, "expectedGroup");
                RequireField(rule.ExpectedRole, rule.ExpectedItemFieldKey, "expectedItem");
                RequireField(rule.ExpectedRole, rule.ExpectedQuantityFieldKey, "expectedQuantity");
                if (!string.IsNullOrWhiteSpace(rule.ExpectedUnitFieldKey))
                {
                    RequireField(rule.ExpectedRole, rule.ExpectedUnitFieldKey, "expectedUnit");
                }
                RequireField(rule.ActualRole, rule.ActualGroupFieldKey, "actualGroup");
                RequireField(rule.ActualRole, rule.ActualItemFieldKey, "actualItem");
                RequireField(rule.ActualRole, rule.ActualQuantityFieldKey, "actualQuantity");
                if (!string.IsNullOrWhiteSpace(rule.ActualUnitFieldKey))
                {
                    RequireField(rule.ActualRole, rule.ActualUnitFieldKey, "actualUnit");
                }
                if (!string.IsNullOrWhiteSpace(rule.ReceiptIdFieldKey))
                {
                    RequireField(rule.ActualRole, rule.ReceiptIdFieldKey, "receiptId");
                }
                break;
        }
    }
}
