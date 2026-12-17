using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Scenarios;
using MesLocalLlm.Infrastructure.Scenarios;

namespace MesLocalLlm.Tests;

/// <summary>
/// Ü2 acceptance tests: versioned scenario loading from scenarios/&lt;id&gt;/v1/scenario.json
/// and startup validation rejecting unknown fields, roles, or operations.
/// </summary>
public sealed class ScenarioRegistryTests
{
    [Fact]
    public void FileSystemScenarioRegistry_LoadsAndValidatesS1AndS2FromRepo()
    {
        var dir = FileSystemScenarioRegistry.ResolveScenariosDirectory(null);
        var registry = new FileSystemScenarioRegistry(dir);

        Assert.Empty(registry.GetLoadErrors());

        var s1 = registry.GetScenario("insurance.claim", "v1");
        var s2 = registry.GetScenario("manufacturing.qc", "v1");
        var s3 = registry.GetScenario("logistics.delivery", "v1");

        Assert.NotNull(s1);
        Assert.NotNull(s2);
        Assert.NotNull(s3);
        Assert.Equal(DataEgressPolicy.LocalOnly, s1!.ParsedMaxEgressPolicy);
        Assert.Equal(DataEgressPolicy.LocalOnly, s2!.ParsedMaxEgressPolicy);
        Assert.Equal(DataEgressPolicy.LocalOnly, s3!.ParsedMaxEgressPolicy);
        Assert.Equal(3, s1.Roles.Count);
        Assert.Single(s2.Roles);
        Assert.True(s2.Roles[0].RepeatingRows);
        Assert.Equal(2, s3.Roles.Count);
    }

    [Fact]
    public void ScenarioValidator_RejectsUnknownOperationAndUnknownField()
    {
        var invalid = new ScenarioDefinition
        {
            Id = "broken.demo",
            Version = "v1",
            Name = "Broken Scenario",
            MaxEgressPolicy = "LocalOnly",
            Roles = [new ScenarioRoleDefinition { Id = "doc", Label = "Doc", MinCount = 1, MaxCount = 1 }],
            Fields = [new ScenarioFieldDefinition { Key = "amount", Label = "Amount", Role = "doc", DataType = "decimal" }],
            Rules =
            [
                new ScenarioRuleDefinition
                {
                    Id = "r1",
                    Title = "Unknown op",
                    Operation = "exec_script",
                    Role = "doc",
                    FieldKey = "amount"
                },
                new ScenarioRuleDefinition
                {
                    Id = "r2",
                    Title = "Unknown field",
                    Operation = ScenarioOperations.Required,
                    Role = "doc",
                    FieldKey = "non_existent_field"
                }
            ]
        };

        var validation = ScenarioValidator.Validate(invalid);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Errors, e => e.Contains("unknown operation", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(validation.Errors, e => e.Contains("unknown target field", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FileSystemScenarioRegistry_DoesNotActivateInvalidScenarioFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"mes_scenarios_{Guid.NewGuid():N}");
        var badDir = Path.Combine(tempRoot, "bad.test", "v1");
        Directory.CreateDirectory(badDir);
        try
        {
            File.WriteAllText(Path.Combine(badDir, "scenario.json"), """
                {
                  "id": "bad.test",
                  "version": "v1",
                  "name": "Invalid",
                  "maxEgressPolicy": "LocalOnly",
                  "roles": [{ "id": "doc", "label": "Doc", "minCount": 1, "maxCount": 1 }],
                  "fields": [{ "key": "x", "label": "X", "role": "doc", "dataType": "decimal" }],
                  "rules": [{ "id": "r1", "title": "Bad", "operation": "eval_js", "role": "doc", "fieldKey": "x" }]
                }
                """);

            var registry = new FileSystemScenarioRegistry(tempRoot);

            Assert.Empty(registry.GetActiveScenarios());
            Assert.Null(registry.GetScenario("bad.test", "v1"));
            Assert.Single(registry.GetLoadErrors());
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
