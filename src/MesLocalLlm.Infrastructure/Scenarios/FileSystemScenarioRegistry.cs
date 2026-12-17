using System.Text.Json;
using MesLocalLlm.Core.Scenarios;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace MesLocalLlm.Infrastructure.Scenarios;

/// <summary>
/// Loads and validates declarative scenario definitions from scenarios/&lt;id&gt;/&lt;version&gt;/scenario.json.
/// Invalid scenarios are rejected at startup and never activated.
/// </summary>
public sealed class FileSystemScenarioRegistry : IScenarioRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly List<ScenarioDefinition> _active = [];
    private readonly List<ScenarioLoadError> _errors = [];

    public FileSystemScenarioRegistry(IConfiguration configuration, ILogger<FileSystemScenarioRegistry> logger)
        : this(ResolveScenariosDirectory(configuration["Scenarios:Directory"]), logger)
    {
    }

    public FileSystemScenarioRegistry(string scenariosRootDirectory, ILogger? logger = null)
    {
        if (!Directory.Exists(scenariosRootDirectory))
        {
            logger?.LogWarning("Scenarios directory '{Dir}' not found; zero scenarios activated.", scenariosRootDirectory);
            return;
        }

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(scenariosRootDirectory, "scenario.json", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            try
            {
                var json = File.ReadAllText(file);
                var def = JsonSerializer.Deserialize<ScenarioDefinition>(json, JsonOptions);
                var validation = ScenarioValidator.Validate(def);
                if (!validation.IsValid || def is null)
                {
                    _errors.Add(new ScenarioLoadError(file, validation.Errors));
                    logger?.LogError("Rejected invalid scenario '{File}': {Errors}", file, string.Join("; ", validation.Errors));
                    continue;
                }

                var key = $"{def.Id}@{def.Version}";
                if (!seenKeys.Add(key))
                {
                    var dupErrors = new[] { $"Duplicate scenario '{key}'." };
                    _errors.Add(new ScenarioLoadError(file, dupErrors));
                    logger?.LogError("Rejected duplicate scenario '{Key}' in '{File}'.", key, file);
                    continue;
                }

                _active.Add(def);
                logger?.LogInformation("Activated scenario '{Id}' ({Version}) from '{File}'.", def.Id, def.Version, file);
            }
            catch (Exception ex)
            {
                _errors.Add(new ScenarioLoadError(file, [ex.Message]));
                logger?.LogError(ex, "Failed to load scenario file '{File}'.", file);
            }
        }
    }

    public IReadOnlyList<ScenarioDefinition> GetActiveScenarios() => _active;

    public ScenarioDefinition? GetScenario(string id, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var matches = _active.Where(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(version))
        {
            return matches.FirstOrDefault(s => string.Equals(s.Version, version, StringComparison.OrdinalIgnoreCase));
        }

        return matches.OrderByDescending(s => s.Version, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    public IReadOnlyList<ScenarioLoadError> GetLoadErrors() => _errors;

    public static string ResolveScenariosDirectory(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        // Walk up from current directory and app base directory to find the repo-level scenarios/ folder.
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "scenarios");
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "scenarios");
    }
}
