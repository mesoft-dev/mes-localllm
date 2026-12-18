namespace MesLocalLlm.Agents.Models;

/// <summary>
/// Configuration options controlling bounded parallelism for independent LLM calls
/// within a single workflow execution.
/// </summary>
public sealed class LlmConcurrencyOptions
{
    public const string SectionName = "Llm";
    public const int DefaultMaxConcurrentCalls = 3;

    /// <summary>
    /// Maximum number of independent LLM calls that a single workflow run may execute concurrently.
    /// Values below 1 are clamped to 1 via <see cref="EffectiveMaxConcurrentCalls"/>.
    /// </summary>
    public int MaxConcurrentCalls { get; set; } = DefaultMaxConcurrentCalls;

    /// <summary>
    /// Effective concurrency limit guaranteed to be at least 1 so semaphore-based limiters never deadlock.
    /// </summary>
    public int EffectiveMaxConcurrentCalls => Math.Max(1, MaxConcurrentCalls);
}
