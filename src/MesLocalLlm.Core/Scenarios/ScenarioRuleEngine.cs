using System.Text.Json;
using MesLocalLlm.Core.Entities;

namespace MesLocalLlm.Core.Scenarios;

/// <summary>
/// Deterministic C# decimal rule engine for declarative scenario definitions.
/// All arithmetic, tolerance checks, unit checks, and grouped reconciliations run in code — never in the LLM.
/// Missing values are never coerced to zero and always produce Unknown.
/// </summary>
public static class ScenarioRuleEngine
{
    public static IReadOnlyList<CaseRuleResult> Evaluate(
        Guid caseId,
        ScenarioDefinition scenario,
        IReadOnlyList<CaseFieldEvidence> evidences,
        IReadOnlySet<string>? onlyRuleIds = null)
    {
        var results = new List<CaseRuleResult>();
        var now = DateTimeOffset.UtcNow;

        foreach (var rule in scenario.Rules)
        {
            if (onlyRuleIds is not null && !onlyRuleIds.Contains(rule.Id))
            {
                continue;
            }

            switch (rule.Operation.ToLowerInvariant())
            {
                case ScenarioOperations.Required:
                    results.Add(EvaluateRequired(caseId, scenario.Version, rule, evidences, now));
                    break;

                case ScenarioOperations.EqualsOp:
                    results.Add(EvaluateEquals(caseId, scenario.Version, rule, evidences, now));
                    break;

                case ScenarioOperations.DifferenceMax:
                    results.Add(EvaluateDifferenceMax(caseId, scenario.Version, rule, evidences, now));
                    break;

                case ScenarioOperations.RangeTolerance:
                    results.AddRange(EvaluateRangeTolerance(caseId, scenario.Version, rule, evidences, now));
                    break;

                case ScenarioOperations.GroupedSumEquals:
                    results.AddRange(EvaluateGroupedSumEquals(caseId, scenario.Version, rule, evidences, now));
                    break;
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the subset of rule IDs in the scenario that depend on a given (role, fieldKey),
    /// allowing incremental recalculation when an expert edits a single field (Ü4).
    /// </summary>
    public static HashSet<string> GetAffectedRuleIds(ScenarioDefinition scenario, string role, string fieldKey)
    {
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool Matches(string? r, string? f) =>
            string.Equals(r, role, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(f, fieldKey, StringComparison.OrdinalIgnoreCase);

        foreach (var rule in scenario.Rules)
        {
            var hit = rule.Operation.ToLowerInvariant() switch
            {
                ScenarioOperations.Required => Matches(rule.Role, rule.FieldKey),
                ScenarioOperations.EqualsOp or ScenarioOperations.DifferenceMax =>
                    Matches(rule.LeftRole, rule.LeftFieldKey) || Matches(rule.RightRole, rule.RightFieldKey),
                ScenarioOperations.RangeTolerance =>
                    Matches(rule.Role, rule.NominalFieldKey) ||
                    Matches(rule.Role, rule.ToleranceFieldKey) ||
                    Matches(rule.Role, rule.MeasuredFieldKey) ||
                    Matches(rule.Role, rule.UnitFieldKey) ||
                    Matches(rule.Role, rule.RowLabelFieldKey),
                ScenarioOperations.GroupedSumEquals =>
                    Matches(rule.ExpectedRole, rule.ExpectedGroupFieldKey) ||
                    Matches(rule.ExpectedRole, rule.ExpectedItemFieldKey) ||
                    Matches(rule.ExpectedRole, rule.ExpectedQuantityFieldKey) ||
                    Matches(rule.ExpectedRole, rule.ExpectedUnitFieldKey) ||
                    Matches(rule.ActualRole, rule.ActualGroupFieldKey) ||
                    Matches(rule.ActualRole, rule.ActualItemFieldKey) ||
                    Matches(rule.ActualRole, rule.ActualQuantityFieldKey) ||
                    Matches(rule.ActualRole, rule.ActualUnitFieldKey) ||
                    Matches(rule.ActualRole, rule.ReceiptIdFieldKey),
                _ => false
            };

            if (hit)
            {
                affected.Add(rule.Id);
            }
        }

        return affected;
    }

    public static RuleOutcome ComputeAggregateOutcome(IReadOnlyList<CaseRuleResult> results)
    {
        if (results.Count == 0)
        {
            return RuleOutcome.NotEvaluated;
        }

        if (results.Any(r => r.Outcome == RuleOutcome.Mismatch))
        {
            return RuleOutcome.Mismatch;
        }

        if (results.Any(r => r.Outcome == RuleOutcome.Unknown))
        {
            return RuleOutcome.Unknown;
        }

        return RuleOutcome.Pass;
    }

    private static CaseRuleResult EvaluateRequired(
        Guid caseId,
        string version,
        ScenarioRuleDefinition rule,
        IReadOnlyList<CaseFieldEvidence> evidences,
        DateTimeOffset now)
    {
        var ev = FindSingle(evidences, rule.Role, rule.FieldKey);
        var hasValue = ev is not null &&
                       (!TurkishValueParser.IsMissing(ev.RawValue) || ev.NormalizedNumber is not null);

        return new CaseRuleResult
        {
            CaseId = caseId,
            RuleId = rule.Id,
            RuleTitle = rule.Title,
            ScenarioVersion = version,
            Outcome = hasValue ? RuleOutcome.Pass : RuleOutcome.Unknown,
            Message = hasValue
                ? $"Zorunlu alan mevcut: {ev!.RawValue}."
                : $"Zorunlu alan ({rule.Role}.{rule.FieldKey}) eksik; manuel kontrol gerekli.",
            ActualValue = ev?.RawValue,
            EvidenceIdsJson = SerializeIds(ev?.Id),
            EvaluatedAtUtc = now
        };
    }

    private static CaseRuleResult EvaluateEquals(
        Guid caseId,
        string version,
        ScenarioRuleDefinition rule,
        IReadOnlyList<CaseFieldEvidence> evidences,
        DateTimeOffset now)
    {
        var left = FindSingle(evidences, rule.LeftRole, rule.LeftFieldKey);
        var right = FindSingle(evidences, rule.RightRole, rule.RightFieldKey);
        var leftVal = TurkishValueParser.NormalizeIdentifier(left?.NormalizedText ?? left?.RawValue);
        var rightVal = TurkishValueParser.NormalizeIdentifier(right?.NormalizedText ?? right?.RawValue);

        if (leftVal is null || rightVal is null)
        {
            return new CaseRuleResult
            {
                CaseId = caseId,
                RuleId = rule.Id,
                RuleTitle = rule.Title,
                ScenarioVersion = version,
                Outcome = RuleOutcome.Unknown,
                Message = "Karşılaştırma için gereken alanlardan biri eksik; sonuç belirsiz.",
                ExpectedValue = leftVal,
                ActualValue = rightVal,
                EvidenceIdsJson = SerializeIds(left?.Id, right?.Id),
                EvaluatedAtUtc = now
            };
        }

        var matched = string.Equals(leftVal, rightVal, StringComparison.OrdinalIgnoreCase);
        return new CaseRuleResult
        {
            CaseId = caseId,
            RuleId = rule.Id,
            RuleTitle = rule.Title,
            ScenarioVersion = version,
            Outcome = matched ? RuleOutcome.Pass : RuleOutcome.Mismatch,
            Message = matched
                ? $"Değerler eşleşti ({leftVal})."
                : $"Değer uyuşmazlığı: '{leftVal}' ile '{rightVal}' farklı.",
            ExpectedValue = leftVal,
            ActualValue = rightVal,
            EvidenceIdsJson = SerializeIds(left?.Id, right?.Id),
            EvaluatedAtUtc = now
        };
    }

    private static CaseRuleResult EvaluateDifferenceMax(
        Guid caseId,
        string version,
        ScenarioRuleDefinition rule,
        IReadOnlyList<CaseFieldEvidence> evidences,
        DateTimeOffset now)
    {
        var actualEv = FindSingle(evidences, rule.LeftRole, rule.LeftFieldKey);
        var limitEv = FindSingle(evidences, rule.RightRole, rule.RightFieldKey);

        var actualNum = actualEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(actualEv?.RawValue);
        var limitNum = limitEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(limitEv?.RawValue);
        var evidenceJson = SerializeIds(actualEv?.Id, limitEv?.Id);

        if (actualNum is null || limitNum is null)
        {
            return new CaseRuleResult
            {
                CaseId = caseId,
                RuleId = rule.Id,
                RuleTitle = rule.Title,
                ScenarioVersion = version,
                Outcome = RuleOutcome.Unknown,
                Message = "Karşılaştırılacak tutar/sayı değerlerinden biri eksik; sıfıra çevrilmedi, sonuç belirsiz.",
                ExpectedValue = limitEv?.RawValue,
                ActualValue = actualEv?.RawValue,
                EvidenceIdsJson = evidenceJson,
                EvaluatedAtUtc = now
            };
        }

        string? unitOrCurrency = null;
        if (rule.RequireSameCurrency)
        {
            var actualCurrency = TurkishValueParser.ExtractCurrency(actualEv?.RawValue, actualEv?.Currency);
            var limitCurrency = TurkishValueParser.ExtractCurrency(limitEv?.RawValue, limitEv?.Currency);

            if (actualCurrency is null || limitCurrency is null)
            {
                return new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    Outcome = RuleOutcome.Unknown,
                    Message = "Para birimi eksik olduğu için tutarlar güvenle karşılaştırılamadı; sonuç belirsiz.",
                    ExpectedValue = limitEv?.RawValue,
                    ActualValue = actualEv?.RawValue,
                    EvidenceIdsJson = evidenceJson,
                    EvaluatedAtUtc = now
                };
            }

            if (!string.Equals(actualCurrency, limitCurrency, StringComparison.OrdinalIgnoreCase))
            {
                return new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"Para birimleri farklı ({actualCurrency} vs {limitCurrency}); kur dönüştürmeden karşılaştırılamaz.",
                    ExpectedValue = $"{TurkishValueParser.FormatDecimalTr(limitNum.Value)} {limitCurrency}",
                    ActualValue = $"{TurkishValueParser.FormatDecimalTr(actualNum.Value)} {actualCurrency}",
                    EvidenceIdsJson = evidenceJson,
                    EvaluatedAtUtc = now
                };
            }

            unitOrCurrency = actualCurrency;
        }
        else if (rule.RequireSameUnit)
        {
            var actualUnit = TurkishValueParser.NormalizeUnit(actualEv?.Unit ?? actualEv?.RawValue);
            var limitUnit = TurkishValueParser.NormalizeUnit(limitEv?.Unit ?? limitEv?.RawValue);
            if (actualUnit is null || limitUnit is null || !string.Equals(actualUnit, limitUnit, StringComparison.OrdinalIgnoreCase))
            {
                return new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    Outcome = RuleOutcome.Unknown,
                    Message = "Birim bilgisi eksik veya uyuşmuyor; sonuç belirsiz.",
                    ExpectedValue = limitEv?.RawValue,
                    ActualValue = actualEv?.RawValue,
                    EvidenceIdsJson = evidenceJson,
                    EvaluatedAtUtc = now
                };
            }

            unitOrCurrency = actualUnit;
        }

        var diff = actualNum.Value - limitNum.Value;
        var suffix = unitOrCurrency is null ? string.Empty : $" {unitOrCurrency}";
        var passed = actualNum.Value <= limitNum.Value;

        return new CaseRuleResult
        {
            CaseId = caseId,
            RuleId = rule.Id,
            RuleTitle = rule.Title,
            ScenarioVersion = version,
            Outcome = passed ? RuleOutcome.Pass : RuleOutcome.Mismatch,
            Message = passed
                ? $"Sınır içinde: {TurkishValueParser.FormatDecimalTr(actualNum.Value)}{suffix} ≤ {TurkishValueParser.FormatDecimalTr(limitNum.Value)}{suffix}."
                : $"Sınır aşımı: {TurkishValueParser.FormatDecimalTr(actualNum.Value)}{suffix}, {TurkishValueParser.FormatDecimalTr(limitNum.Value)}{suffix} değerinin {TurkishValueParser.FormatDecimalTr(diff)}{suffix} üzerinde.",
            ExpectedValue = $"{TurkishValueParser.FormatDecimalTr(limitNum.Value)}{suffix}",
            ActualValue = $"{TurkishValueParser.FormatDecimalTr(actualNum.Value)}{suffix}",
            Difference = diff,
            Unit = unitOrCurrency,
            EvidenceIdsJson = evidenceJson,
            EvaluatedAtUtc = now
        };
    }

    private static List<CaseRuleResult> EvaluateRangeTolerance(
        Guid caseId,
        string version,
        ScenarioRuleDefinition rule,
        IReadOnlyList<CaseFieldEvidence> evidences,
        DateTimeOffset now)
    {
        var roleEvidences = evidences
            .Where(e => string.Equals(e.Role, rule.Role, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var rowIndices = roleEvidences
            .Select(e => e.RowIndex ?? 0)
            .Distinct()
            .OrderBy(i => i)
            .ToList();

        if (rowIndices.Count == 0)
        {
            return
            [
                new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    Outcome = RuleOutcome.Unknown,
                    Message = "Değerlendirilecek ölçüm satırı bulunamadı.",
                    EvaluatedAtUtc = now
                }
            ];
        }

        var results = new List<CaseRuleResult>();
        foreach (var rowIdx in rowIndices)
        {
            var rowItems = roleEvidences.Where(e => (e.RowIndex ?? 0) == rowIdx).ToList();
            CaseFieldEvidence? GetRowField(string? key) =>
                string.IsNullOrWhiteSpace(key)
                    ? null
                    : rowItems.FirstOrDefault(e => string.Equals(e.FieldKey, key, StringComparison.OrdinalIgnoreCase));

            var labelEv = GetRowField(rule.RowLabelFieldKey);
            var nominalEv = GetRowField(rule.NominalFieldKey);
            var toleranceEv = GetRowField(rule.ToleranceFieldKey);
            var measuredEv = GetRowField(rule.MeasuredFieldKey);
            var unitEv = GetRowField(rule.UnitFieldKey);

            var label = labelEv?.RawValue ?? $"Satır {rowIdx}";
            var idsJson = SerializeIds(rowItems.Select(x => x.Id));

            var unit = TurkishValueParser.NormalizeUnit(unitEv?.Unit ?? unitEv?.RawValue ?? measuredEv?.Unit ?? nominalEv?.Unit);
            var nominal = nominalEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(nominalEv?.RawValue);
            var tolerance = toleranceEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(toleranceEv?.RawValue);
            var measured = measuredEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(measuredEv?.RawValue);

            if (rule.RequireKnownUnit && unit is null)
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = rowIdx,
                    GroupKey = label,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"Satır {rowIdx} ({label}): birim bilinmiyor veya eksik; manuel inceleme gerekli.",
                    ActualValue = measuredEv?.RawValue,
                    EvidenceIdsJson = idsJson,
                    EvaluatedAtUtc = now
                });
                continue;
            }

            if (nominal is null || tolerance is null || measured is null || tolerance < 0)
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = rowIdx,
                    GroupKey = label,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"Satır {rowIdx} ({label}): ölçüm, nominal veya tolerans değeri eksik; sıfıra çevrilmedi, sonuç belirsiz.",
                    ExpectedValue = nominal is not null && tolerance is not null
                        ? $"{TurkishValueParser.FormatDecimalTr(nominal.Value)} ± {TurkishValueParser.FormatDecimalTr(tolerance.Value)} {unit}".Trim()
                        : null,
                    ActualValue = measuredEv?.RawValue,
                    Unit = unit,
                    EvidenceIdsJson = idsJson,
                    EvaluatedAtUtc = now
                });
                continue;
            }

            var min = nominal.Value - tolerance.Value;
            var max = nominal.Value + tolerance.Value;
            var suffix = unit is null ? string.Empty : $" {unit}";
            var expectedText = $"{TurkishValueParser.FormatDecimalTr(nominal.Value)} ± {TurkishValueParser.FormatDecimalTr(tolerance.Value)}{suffix}";
            var actualText = $"{TurkishValueParser.FormatDecimalTr(measured.Value)}{suffix}";

            if (measured.Value >= min && measured.Value <= max)
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = rowIdx,
                    GroupKey = label,
                    Outcome = RuleOutcome.Pass,
                    Message = $"Satır {rowIdx} ({label}): {actualText} tolerans aralığında ({expectedText}).",
                    ExpectedValue = expectedText,
                    ActualValue = actualText,
                    Difference = 0m,
                    Unit = unit,
                    EvidenceIdsJson = idsJson,
                    EvaluatedAtUtc = now
                });
            }
            else if (measured.Value > max)
            {
                var diff = measured.Value - max;
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = rowIdx,
                    GroupKey = label,
                    Outcome = RuleOutcome.Mismatch,
                    Message = $"Satır {rowIdx} ({label}): {actualText}, üst sınırı ({TurkishValueParser.FormatDecimalTr(max)}{suffix}) {TurkishValueParser.FormatDecimalTr(diff)}{suffix} aşıyor.",
                    ExpectedValue = expectedText,
                    ActualValue = actualText,
                    Difference = diff,
                    Unit = unit,
                    EvidenceIdsJson = idsJson,
                    EvaluatedAtUtc = now
                });
            }
            else
            {
                var diff = measured.Value - min;
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = rowIdx,
                    GroupKey = label,
                    Outcome = RuleOutcome.Mismatch,
                    Message = $"Satır {rowIdx} ({label}): {actualText}, alt sınırın ({TurkishValueParser.FormatDecimalTr(min)}{suffix}) {TurkishValueParser.FormatDecimalTr(Math.Abs(diff))}{suffix} altında.",
                    ExpectedValue = expectedText,
                    ActualValue = actualText,
                    Difference = diff,
                    Unit = unit,
                    EvidenceIdsJson = idsJson,
                    EvaluatedAtUtc = now
                });
            }
        }

        return results;
    }

    private static List<CaseRuleResult> EvaluateGroupedSumEquals(
        Guid caseId,
        string version,
        ScenarioRuleDefinition rule,
        IReadOnlyList<CaseFieldEvidence> evidences,
        DateTimeOffset now)
    {
        var expectedRows = ExtractGroupedRows(
            evidences,
            rule.ExpectedRole,
            rule.ExpectedGroupFieldKey,
            rule.ExpectedItemFieldKey,
            rule.ExpectedQuantityFieldKey,
            rule.ExpectedUnitFieldKey,
            receiptIdFieldKey: null);

        var actualRows = ExtractGroupedRows(
            evidences,
            rule.ActualRole,
            rule.ActualGroupFieldKey,
            rule.ActualItemFieldKey,
            rule.ActualQuantityFieldKey,
            rule.ActualUnitFieldKey,
            rule.ReceiptIdFieldKey);

        if (expectedRows.Count == 0)
        {
            return
            [
                new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    Outcome = RuleOutcome.Unknown,
                    Message = "Beklenen sevk/kalem satırı bulunamadı.",
                    EvaluatedAtUtc = now
                }
            ];
        }

        var results = new List<CaseRuleResult>();
        foreach (var exp in expectedRows)
        {
            var groupLabel = $"{exp.Group ?? "?"} / {exp.Item ?? "?"} ({exp.Unit ?? "?"})";
            if (exp.Group is null || exp.Item is null || exp.Unit is null || exp.Quantity is null)
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = exp.RowIndex,
                    GroupKey = groupLabel,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"Sevk satırı eksik alan içeriyor ({groupLabel}); mutabakat belirsiz.",
                    EvidenceIdsJson = SerializeIds(exp.EvidenceIds),
                    EvaluatedAtUtc = now
                });
                continue;
            }

            var matchingActuals = actualRows
                .Where(a =>
                    string.Equals(a.Group, exp.Group, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Item, exp.Item, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Unit, exp.Unit, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var allIds = exp.EvidenceIds.Concat(matchingActuals.SelectMany(a => a.EvidenceIds)).ToList();

            if (matchingActuals.Any(a => a.Quantity is null))
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = exp.RowIndex,
                    GroupKey = groupLabel,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"'{groupLabel}' için eksik teslim miktarı içeren tutanak var; sonuç belirsiz.",
                    EvidenceIdsJson = SerializeIds(allIds),
                    EvaluatedAtUtc = now
                });
                continue;
            }

            // Deduplicate by receipt ID; detect conflicting duplicate receipt versions.
            var seenReceipts = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var conflictFound = false;
            decimal actualTotal = 0m;

            foreach (var act in matchingActuals)
            {
                if (act.ReceiptId is not null)
                {
                    if (seenReceipts.TryGetValue(act.ReceiptId, out var prevQty))
                    {
                        if (prevQty != act.Quantity!.Value)
                        {
                            conflictFound = true;
                            break;
                        }

                        // Exact duplicate receipt copy: do not double-count.
                        continue;
                    }

                    seenReceipts[act.ReceiptId] = act.Quantity!.Value;
                }

                actualTotal += act.Quantity!.Value;
            }

            if (conflictFound)
            {
                results.Add(new CaseRuleResult
                {
                    CaseId = caseId,
                    RuleId = rule.Id,
                    RuleTitle = rule.Title,
                    ScenarioVersion = version,
                    RowIndex = exp.RowIndex,
                    GroupKey = groupLabel,
                    Outcome = RuleOutcome.Unknown,
                    Message = $"'{groupLabel}' için aynı tutanak numarasında çelişkili miktarlar bulundu; manuel inceleme gerekli.",
                    ExpectedValue = $"{TurkishValueParser.FormatDecimalTr(exp.Quantity.Value)} {exp.Unit}",
                    EvidenceIdsJson = SerializeIds(allIds),
                    Unit = exp.Unit,
                    EvaluatedAtUtc = now
                });
                continue;
            }

            var diff = actualTotal - exp.Quantity.Value;
            var passed = diff == 0m;
            var message = passed
                ? $"Mutabık ({groupLabel}): {TurkishValueParser.FormatDecimalTr(actualTotal)} {exp.Unit} / {TurkishValueParser.FormatDecimalTr(exp.Quantity.Value)} {exp.Unit}."
                : diff < 0
                    ? $"Eksik teslimat ({groupLabel}): {TurkishValueParser.FormatDecimalTr(Math.Abs(diff))} {exp.Unit} açık ({TurkishValueParser.FormatDecimalTr(actualTotal)} / {TurkishValueParser.FormatDecimalTr(exp.Quantity.Value)} {exp.Unit})."
                    : $"Fazla teslimat ({groupLabel}): {TurkishValueParser.FormatDecimalTr(diff)} {exp.Unit} fazla ({TurkishValueParser.FormatDecimalTr(actualTotal)} / {TurkishValueParser.FormatDecimalTr(exp.Quantity.Value)} {exp.Unit}).";

            results.Add(new CaseRuleResult
            {
                CaseId = caseId,
                RuleId = rule.Id,
                RuleTitle = rule.Title,
                ScenarioVersion = version,
                RowIndex = exp.RowIndex,
                GroupKey = groupLabel,
                Outcome = passed ? RuleOutcome.Pass : RuleOutcome.Mismatch,
                Message = message,
                ExpectedValue = $"{TurkishValueParser.FormatDecimalTr(exp.Quantity.Value)} {exp.Unit}",
                ActualValue = $"{TurkishValueParser.FormatDecimalTr(actualTotal)} {exp.Unit}",
                Difference = diff,
                Unit = exp.Unit,
                EvidenceIdsJson = SerializeIds(allIds),
                EvaluatedAtUtc = now
            });
        }

        return results;
    }

    private sealed record GroupedRow(
        Guid DocumentId,
        int RowIndex,
        string? Group,
        string? Item,
        decimal? Quantity,
        string? Unit,
        string? ReceiptId,
        List<Guid> EvidenceIds);

    private static List<GroupedRow> ExtractGroupedRows(
        IReadOnlyList<CaseFieldEvidence> evidences,
        string? role,
        string? groupKey,
        string? itemKey,
        string? quantityKey,
        string? unitKey,
        string? receiptIdFieldKey)
    {
        var roleItems = evidences
            .Where(e => string.Equals(e.Role, role, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var groups = roleItems
            .GroupBy(e => (e.DocumentId, RowIndex: e.RowIndex ?? 0))
            .OrderBy(g => g.Key.DocumentId)
            .ThenBy(g => g.Key.RowIndex);

        var rows = new List<GroupedRow>();
        foreach (var g in groups)
        {
            var list = g.ToList();
            CaseFieldEvidence? Find(string? fieldKey) =>
                string.IsNullOrWhiteSpace(fieldKey)
                    ? null
                    : list.FirstOrDefault(e => string.Equals(e.FieldKey, fieldKey, StringComparison.OrdinalIgnoreCase))
                      ?? roleItems.FirstOrDefault(e => e.DocumentId == g.Key.DocumentId && e.RowIndex == null && string.Equals(e.FieldKey, fieldKey, StringComparison.OrdinalIgnoreCase));

            var grpEv = Find(groupKey);
            var itemEv = Find(itemKey);
            var qtyEv = Find(quantityKey);
            var unitEv = Find(unitKey);
            var receiptEv = Find(receiptIdFieldKey);

            // Skip header-only rows if none of the item/quantity fields appear on this row index.
            if (g.Key.RowIndex == 0 && itemEv is null && qtyEv is null && roleItems.Any(e => e.DocumentId == g.Key.DocumentId && e.RowIndex is > 0))
            {
                continue;
            }

            var ids = new[] { grpEv, itemEv, qtyEv, unitEv, receiptEv }
                .Where(x => x is not null)
                .Select(x => x!.Id)
                .Distinct()
                .ToList();

            rows.Add(new GroupedRow(
                g.Key.DocumentId,
                g.Key.RowIndex,
                TurkishValueParser.NormalizeIdentifier(grpEv?.NormalizedText ?? grpEv?.RawValue),
                TurkishValueParser.NormalizeIdentifier(itemEv?.NormalizedText ?? itemEv?.RawValue),
                qtyEv?.NormalizedNumber ?? TurkishValueParser.TryParseDecimal(qtyEv?.RawValue),
                TurkishValueParser.NormalizeUnit(unitEv?.Unit ?? unitEv?.RawValue ?? qtyEv?.Unit),
                TurkishValueParser.NormalizeIdentifier(receiptEv?.NormalizedText ?? receiptEv?.RawValue),
                ids));
        }

        return rows;
    }

    private static CaseFieldEvidence? FindSingle(IReadOnlyList<CaseFieldEvidence> evidences, string? role, string? fieldKey) =>
        evidences.FirstOrDefault(e =>
            string.Equals(e.Role, role, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.FieldKey, fieldKey, StringComparison.OrdinalIgnoreCase));

    private static string SerializeIds(params Guid?[] ids) =>
        JsonSerializer.Serialize(ids.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList());

    private static string SerializeIds(IEnumerable<Guid> ids) =>
        JsonSerializer.Serialize(ids.Distinct().ToList());
}
