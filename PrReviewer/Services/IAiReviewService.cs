using PrReviewer.Models;

namespace PrReviewer.Services;

/// <summary>
/// Contract for AI-powered pull request code review.
/// </summary>
public interface IAiReviewService
{
    /// <summary>Returns the list of models the user can choose from.</summary>
    IReadOnlyList<AiModelOption> GetAvailableModels();

    /// <summary>
    /// Analyses the pull request diffs using the specified model
    /// and returns a list of issues plus token usage info.
    /// </summary>
    Task<(List<ReviewIssue> Issues, string OverallSummary, AiUsageInfo Usage)> ReviewPullRequestAsync(
        PullRequestDetails prDetails,
        List<PrFileChange> fileChanges,
        string modelId);
}
