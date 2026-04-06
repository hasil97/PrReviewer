using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PrReviewer.Models;
using PrReviewer.Services;

namespace PrReviewer.Pages;

public class IndexModel : PageModel
{
    private readonly PrReviewOrchestrator _orchestrator;
    private readonly IAiReviewService _aiReviewService;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        PrReviewOrchestrator orchestrator,
        IAiReviewService aiReviewService,
        ILogger<IndexModel> logger)
    {
        _orchestrator    = orchestrator;
        _aiReviewService = aiReviewService;
        _logger          = logger;
    }

    [BindProperty]
    public string PrUrl { get; set; } = string.Empty;

    [BindProperty]
    public string SelectedModel { get; set; } = "gpt-4o";

    public List<AiModelOption> AvailableModels { get; private set; } = new();
    public PrReviewResult? ReviewResult { get; private set; }
    public string? ErrorMessage { get; private set; }

    // Auth state — GitHub OAuth session
    public bool IsGitHubLoggedIn => !string.IsNullOrEmpty(HttpContext.Session.GetString("GitHubAccessToken"));
    public string? GitHubLogin   => HttpContext.Session.GetString("GitHubLogin");
    public string? GitHubAvatar  => HttpContext.Session.GetString("GitHubAvatarUrl");

    public void OnGet()
    {
        AvailableModels = _aiReviewService.GetAvailableModels().ToList();

        // Surface query-string error from OAuth redirects
        if (Request.Query.TryGetValue("error", out var err))
            ErrorMessage = err.ToString();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        AvailableModels = _aiReviewService.GetAvailableModels().ToList();

        if (string.IsNullOrWhiteSpace(PrUrl))
        {
            ErrorMessage = "Please enter a pull request URL.";
            return Page();
        }

        if (!IsGitHubLoggedIn)
        {
            ErrorMessage = "Please sign in with your GitHub account to use the Copilot AI review.";
            return Page();
        }

        _logger.LogInformation("Review requested for URL: {Url} using model {Model}", PrUrl, SelectedModel);

        var (result, error) = await _orchestrator.ReviewAsync(PrUrl, SelectedModel);

        ReviewResult = result;
        ErrorMessage = error;
        return Page();
    }
}

