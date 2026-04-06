using PrReviewer.Models;
using PrReviewer.Services;

namespace PrReviewer.Services;

/// <summary>
/// Orchestrates the full PR review flow: parse URL → fetch PR data → AI review.
/// </summary>
public sealed class PrReviewOrchestrator
{
    private readonly IAzureDevOpsService _azureDevOpsService;
    private readonly IAiReviewService _aiReviewService;
    private readonly ILogger<PrReviewOrchestrator> _logger;

    public PrReviewOrchestrator(
        IAzureDevOpsService azureDevOpsService,
        IAiReviewService aiReviewService,
        ILogger<PrReviewOrchestrator> logger)
    {
        _azureDevOpsService = azureDevOpsService;
        _aiReviewService    = aiReviewService;
        _logger             = logger;
    }

    /// <summary>
    /// Runs the complete review pipeline for a given Azure DevOps PR URL.
    /// Returns null and an error message if the URL is invalid.
    /// </summary>
    public async Task<(PrReviewResult? Result, string? Error)> ReviewAsync(string prUrl, string modelId = "gpt-4o")
    {
        // 1. Parse URL
        var components = _azureDevOpsService.ParsePrUrl(prUrl);
        if (components is null)
            return (null, "Invalid Azure DevOps pull request URL. Expected format: https://dev.azure.com/{org}/{project}/_git/{repo}/pullrequest/{id}");

        _logger.LogInformation(
            "Starting review for PR #{Id} in {Org}/{Project}/{Repo}",
            components.PullRequestId, components.Organization, components.Project, components.RepositoryId);

        // 2. Fetch PR details
        PullRequestDetails prDetails;
        try
        {
            prDetails = await _azureDevOpsService.GetPullRequestDetailsAsync(components);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to fetch PR details");
            return (null, ex.Message);
        }

        // 3. Fetch file changes
        List<PrFileChange> fileChanges;
        try
        {
            fileChanges = await _azureDevOpsService.GetPullRequestFileChangesAsync(components);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(ex, "Failed to fetch PR file changes");
            // Don't abort – we can still review without diffs
            fileChanges = new List<PrFileChange>();
        }

        // 4. AI review
        var (issues, summary, usage) = await _aiReviewService.ReviewPullRequestAsync(prDetails, fileChanges, modelId);

        var result = new PrReviewResult
        {
            PrDetails      = prDetails,
            FileChanges    = fileChanges,
            Issues         = issues,
            OverallSummary = summary,
            UsageInfo      = usage,
            ReviewedAt     = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss UTC")
        };

        return (result, null);
    }
}
