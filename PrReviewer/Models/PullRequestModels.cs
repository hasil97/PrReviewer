namespace PrReviewer.Models;

/// <summary>
/// Parsed components from an Azure DevOps pull request URL.
/// </summary>
public class AzurePrUrlComponents
{
    public string Organization { get; set; } = string.Empty;
    public string Project { get; set; } = string.Empty;
    public string RepositoryId { get; set; } = string.Empty;
    public int PullRequestId { get; set; }
}

/// <summary>
/// Details of an Azure DevOps pull request author.
/// </summary>
public class PrAuthor
{
    public string DisplayName { get; set; } = string.Empty;
    public string UniqueName { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
}

/// <summary>
/// Core pull request information fetched from Azure DevOps.
/// </summary>
public class PullRequestDetails
{
    public int PullRequestId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public PrAuthor CreatedBy { get; set; } = new();
    public DateTime CreationDate { get; set; }
    public string SourceBranch { get; set; } = string.Empty;
    public string TargetBranch { get; set; } = string.Empty;
    public string RepositoryName { get; set; } = string.Empty;
    public string WebUrl { get; set; } = string.Empty;
}

/// <summary>
/// A single changed file in the PR with its diff content.
/// </summary>
public class PrFileChange
{
    public string FilePath { get; set; } = string.Empty;
    public string ChangeType { get; set; } = string.Empty;
    public string DiffContent { get; set; } = string.Empty;
    public int AddedLines { get; set; }
    public int DeletedLines { get; set; }
}

/// <summary>
/// A single issue or suggestion identified by the AI reviewer.
/// </summary>
public class ReviewIssue
{
    public string Severity { get; set; } = "Info";
    public string Category { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? SuggestedFix { get; set; }
    public int? LineNumber { get; set; }

    public string SeverityBadgeClass => Severity switch
    {
        "Critical"   => "badge-danger",
        "Warning"    => "badge-warning",
        "Suggestion" => "badge-primary",
        _            => "badge-secondary"
    };

    public string CategoryIcon => Category switch
    {
        "Logic"            => "🧠",
        "NamingConvention" => "🏷️",
        "CodingStandard"   => "📏",
        "Security"         => "🔒",
        "Performance"      => "⚡",
        "Formatting"       => "🎨",
        _                  => "💡"
    };
}

/// <summary>
/// Token usage and cost info returned by the AI model.
/// </summary>
public class AiUsageInfo
{
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public string ModelUsed { get; set; } = string.Empty;

    /// <summary>Estimated cost in USD based on public GitHub Copilot / OpenAI pricing.</summary>
    public decimal EstimatedCostUsd { get; set; }
}

/// <summary>
/// Describes an available AI model the user can select.
/// </summary>
public class AiModelOption
{
    public string Id { get; set; } = string.Empty;        // e.g. "gpt-4o"
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int ContextWindow { get; set; }
    public bool IsDefault { get; set; }

    /// <summary>Cost per 1 000 input tokens in USD (for estimation).</summary>
    public decimal CostPer1KInputTokens { get; set; }
    /// <summary>Cost per 1 000 output tokens in USD.</summary>
    public decimal CostPer1KOutputTokens { get; set; }
}

/// <summary>
/// The complete AI review result for a pull request.
/// </summary>
public class PrReviewResult
{
    public PullRequestDetails PrDetails { get; set; } = new();
    public List<PrFileChange> FileChanges { get; set; } = new();
    public List<ReviewIssue> Issues { get; set; } = new();
    public string OverallSummary { get; set; } = string.Empty;
    public string ReviewedAt { get; set; } = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss UTC");
    public AiUsageInfo? UsageInfo { get; set; }

    public int CriticalCount   => Issues.Count(i => i.Severity == "Critical");
    public int WarningCount    => Issues.Count(i => i.Severity == "Warning");
    public int SuggestionCount => Issues.Count(i => i.Severity == "Suggestion");
    public int InfoCount       => Issues.Count(i => i.Severity == "Info");
    public bool HasIssues      => Issues.Count > 0;
}

/// <summary>
/// View model used by the index page.
/// </summary>
public class IndexViewModel
{
    public string PrUrl { get; set; } = string.Empty;
    public string SelectedModel { get; set; } = "gpt-4o";
    public PrReviewResult? ReviewResult { get; set; }
    public string? ErrorMessage { get; set; }
    public bool IsLoading { get; set; }
    public List<AiModelOption> AvailableModels { get; set; } = new();
}
