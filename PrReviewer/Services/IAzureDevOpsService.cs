using PrReviewer.Models;

namespace PrReviewer.Services;

/// <summary>
/// Contract for fetching pull request data from Azure DevOps.
/// </summary>
public interface IAzureDevOpsService
{
    /// <summary>
    /// Parses an Azure DevOps pull request URL and returns its components.
    /// </summary>
    AzurePrUrlComponents? ParsePrUrl(string prUrl);

    /// <summary>
    /// Fetches the pull request metadata (title, description, author, etc.).
    /// </summary>
    Task<PullRequestDetails> GetPullRequestDetailsAsync(AzurePrUrlComponents urlComponents);

    /// <summary>
    /// Fetches all file changes (diffs) for the pull request.
    /// </summary>
    Task<List<PrFileChange>> GetPullRequestFileChangesAsync(AzurePrUrlComponents urlComponents);
}
