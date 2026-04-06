using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrReviewer.Models;

namespace PrReviewer.Services;

/// <summary>
/// Uses the GitHub Copilot Chat Completions API to review pull request code changes.
/// The user authenticates via their GitHub account (OAuth) and the token is passed
/// through from the session — no hardcoded keys needed at runtime.
/// </summary>
public sealed class AiReviewService : IAiReviewService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _config;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<AiReviewService> _logger;

    // ── Available Copilot models (public GitHub Copilot catalogue) ────────────
    private static readonly List<AiModelOption> Models = new()
    {
        new AiModelOption
        {
            Id                    = "gpt-4o",
            DisplayName           = "GPT-4o (Recommended)",
            Description           = "Most capable multimodal model. Best for complex logic and nuanced review.",
            ContextWindow         = 128_000,
            IsDefault             = true,
            CostPer1KInputTokens  = 0.005m,
            CostPer1KOutputTokens = 0.015m
        },
        new AiModelOption
        {
            Id                    = "gpt-4o-mini",
            DisplayName           = "GPT-4o Mini",
            Description           = "Faster and cheaper. Good for straightforward naming/formatting checks.",
            ContextWindow         = 128_000,
            CostPer1KInputTokens  = 0.00015m,
            CostPer1KOutputTokens = 0.0006m
        },
        new AiModelOption
        {
            Id                    = "gpt-4-turbo",
            DisplayName           = "GPT-4 Turbo",
            Description           = "Strong reasoning with a 128K context window.",
            ContextWindow         = 128_000,
            CostPer1KInputTokens  = 0.01m,
            CostPer1KOutputTokens = 0.03m
        },
        new AiModelOption
        {
            Id                    = "o1-mini",
            DisplayName           = "o1-mini",
            Description           = "OpenAI reasoning model. Excellent for logic and security analysis.",
            ContextWindow         = 128_000,
            CostPer1KInputTokens  = 0.003m,
            CostPer1KOutputTokens = 0.012m
        },
        new AiModelOption
        {
            Id                    = "claude-3.5-sonnet",
            DisplayName           = "Claude 3.5 Sonnet (Anthropic)",
            Description           = "Available via GitHub Copilot. Strong at code understanding.",
            ContextWindow         = 200_000,
            CostPer1KInputTokens  = 0.003m,
            CostPer1KOutputTokens = 0.015m
        }
    };

    public AiReviewService(
        HttpClient httpClient,
        IConfiguration config,
        IHttpContextAccessor httpContextAccessor,
        ILogger<AiReviewService> logger)
    {
        _httpClient          = httpClient;
        _config              = config;
        _httpContextAccessor = httpContextAccessor;
        _logger              = logger;
    }

    public IReadOnlyList<AiModelOption> GetAvailableModels() => Models.AsReadOnly();

    // ──────────────────────────────────────────────────────────────────────────
    // Public review method
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<(List<ReviewIssue> Issues, string OverallSummary, AiUsageInfo Usage)> ReviewPullRequestAsync(
        PullRequestDetails prDetails,
        List<PrFileChange> fileChanges,
        string modelId)
    {
        var model  = Models.FirstOrDefault(m => m.Id == modelId) ?? Models.First(m => m.IsDefault);
        var prompt = BuildPrompt(prDetails, fileChanges);

        try
        {
            var (rawJson, usage) = await CallCopilotApiAsync(prompt, model);
            var (issues, summary) = ParseAiResponse(rawJson, model);
            usage.ModelUsed = model.DisplayName;
            return (issues, summary, usage);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI review failed for PR #{PrId} using model {Model}", prDetails.PullRequestId, modelId);
            return (
                new List<ReviewIssue>
                {
                    new() {
                        Severity    = "Warning",
                        Category    = "System",
                        FilePath    = "N/A",
                        Description = $"AI review could not be completed: {ex.Message}"
                    }
                },
                "AI review could not be completed due to an error.",
                new AiUsageInfo { ModelUsed = model.DisplayName }
            );
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // GitHub Copilot API call
    // ──────────────────────────────────────────────────────────────────────────

    private async Task<(string RawJson, AiUsageInfo Usage)> CallCopilotApiAsync(string prompt, AiModelOption model)
    {
        var token = GetGitHubToken();

        var endpoint = _config["GitHubCopilot:ApiEndpoint"]
                       ?? "https://api.githubcopilot.com/chat/completions";

        var requestBody = new
        {
            model    = model.Id,
            messages = new[]
            {
                new { role = "system", content = "You are an expert code reviewer. Always respond with valid JSON only. Never include markdown fences." },
                new { role = "user",   content = prompt }
            },
            temperature = 0.2,
            max_tokens  = 4096,
            stream      = false
        };

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(requestBody),
                Encoding.UTF8,
                "application/json")
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Copilot-Integration-Id", "pr-ai-reviewer");
        request.Headers.Add("Editor-Version",         "pr-ai-reviewer/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        _logger.LogInformation("Calling GitHub Copilot API with model {Model}", model.Id);

        var response = await _httpClient.SendAsync(request);
        var body     = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized => "GitHub token is invalid or expired. Please sign in again.",
                System.Net.HttpStatusCode.Forbidden    => "This GitHub account does not have an active Copilot subscription, or the model is not available.",
                System.Net.HttpStatusCode.TooManyRequests => "GitHub Copilot rate limit reached. Please wait a moment and try again.",
                _ => $"HTTP {(int)response.StatusCode}: {response.ReasonPhrase}"
            };
            throw new InvalidOperationException($"GitHub Copilot API error: {hint}\nDetails: {body[..Math.Min(400, body.Length)]}");
        }

        using var doc      = JsonDocument.Parse(body);
        var root           = doc.RootElement;
        var content        = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        var usageNode      = root.GetProperty("usage");
        var promptTokens   = usageNode.GetProperty("prompt_tokens").GetInt32();
        var completionToks = usageNode.GetProperty("completion_tokens").GetInt32();
        var totalToks      = usageNode.GetProperty("total_tokens").GetInt32();

        var estimatedCost =
            (promptTokens   / 1000m) * model.CostPer1KInputTokens +
            (completionToks / 1000m) * model.CostPer1KOutputTokens;

        var usage = new AiUsageInfo
        {
            PromptTokens      = promptTokens,
            CompletionTokens  = completionToks,
            TotalTokens       = totalToks,
            EstimatedCostUsd  = Math.Round(estimatedCost, 6)
        };

        return (content, usage);
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Token resolution — session first, config fallback
    // ──────────────────────────────────────────────────────────────────────────

    private string GetGitHubToken()
    {
        // Try to get the GitHub OAuth token stored in the session after login
        var ctx = _httpContextAccessor.HttpContext;
        if (ctx is not null)
        {
            var sessionToken = ctx.Session.GetString("GitHubAccessToken");
            if (!string.IsNullOrWhiteSpace(sessionToken))
                return sessionToken;
        }

        // Fall back to configured static token (for dev/testing)
        var configToken = _config["GitHubCopilot:Token"];
        if (!string.IsNullOrWhiteSpace(configToken) && !configToken.StartsWith("YOUR_"))
            return configToken;

        throw new InvalidOperationException(
            "No GitHub token found. Please sign in with your GitHub account using the 'Login with GitHub' button.");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Prompt construction
    // ──────────────────────────────────────────────────────────────────────────

    private static string BuildPrompt(PullRequestDetails pr, List<PrFileChange> changes)
    {
        var sb = new StringBuilder();

        sb.AppendLine("You are an expert software engineer performing a thorough code review.");
        sb.AppendLine("Your task is to analyse the following Azure DevOps pull request and identify ALL issues.");
        sb.AppendLine();
        sb.AppendLine("## Pull Request Information");
        sb.AppendLine($"- **Title:** {pr.Title}");
        sb.AppendLine($"- **Description:** {(string.IsNullOrWhiteSpace(pr.Description) ? "(none provided)" : pr.Description)}");
        sb.AppendLine($"- **Author:** {pr.CreatedBy.DisplayName} ({pr.CreatedBy.UniqueName})");
        sb.AppendLine($"- **Source Branch:** {pr.SourceBranch}  →  **Target Branch:** {pr.TargetBranch}");
        sb.AppendLine($"- **Repository:** {pr.RepositoryName}");
        sb.AppendLine();
        sb.AppendLine("## Changed Files");

        foreach (var file in changes.Take(20))
        {
            sb.AppendLine($"### {file.ChangeType.ToUpperInvariant()}: {file.FilePath}");
            sb.AppendLine("```");
            sb.AppendLine(file.DiffContent?.Length > 4000
                ? file.DiffContent[..4000] + "\n... [truncated]"
                : file.DiffContent);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        sb.AppendLine("## Review Instructions");
        sb.AppendLine("Identify issues in these categories:");
        sb.AppendLine("1. **Logic** – wrong algorithms, missing null checks, edge cases, off-by-one errors");
        sb.AppendLine("2. **NamingConvention** – non-standard C# names (PascalCase for types/methods, camelCase for locals)");
        sb.AppendLine("3. **CodingStandard** – inconsistencies with patterns visible in the codebase, magic numbers, hardcoded strings, missing XML docs");
        sb.AppendLine("4. **Security** – injection risks, hardcoded secrets, missing input validation");
        sb.AppendLine("5. **Performance** – N+1 queries, unnecessary allocations, missing async/await");
        sb.AppendLine("6. **Formatting** – inconsistent indentation or brace style");
        sb.AppendLine();
        sb.AppendLine("## Response Format");
        sb.AppendLine("Respond with a JSON object with exactly two fields:");
        sb.AppendLine("- `summary`: concise overall review (2-4 sentences)");
        sb.AppendLine("- `issues`: array of objects each with: severity (Critical|Warning|Suggestion|Info), category, filePath, lineNumber (int or null), description, suggestedFix (code string or null)");
        sb.AppendLine("Return ONLY raw JSON. No markdown fences.");

        return sb.ToString();
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Response parsing
    // ──────────────────────────────────────────────────────────────────────────

    private (List<ReviewIssue> Issues, string Summary) ParseAiResponse(string rawJson, AiModelOption model)
    {
        rawJson = rawJson.Trim();
        if (rawJson.StartsWith("```")) { var nl = rawJson.IndexOf('\n'); rawJson = nl >= 0 ? rawJson[(nl + 1)..] : rawJson[3..]; }
        if (rawJson.EndsWith("```")) rawJson = rawJson[..^3];
        rawJson = rawJson.Trim();

        try
        {
            using var doc  = JsonDocument.Parse(rawJson);
            var root       = doc.RootElement;
            var summary    = root.TryGetProperty("summary",    out var sp) ? sp.GetString() ?? string.Empty : string.Empty;
            var issues     = new List<ReviewIssue>();

            if (root.TryGetProperty("issues", out var ip) && ip.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ip.EnumerateArray())
                {
                    var issue = new ReviewIssue
                    {
                        Severity     = item.TryGetProperty("severity",     out var sv) ? sv.GetString() ?? "Info"            : "Info",
                        Category     = item.TryGetProperty("category",     out var cv) ? cv.GetString() ?? "CodingStandard"  : "CodingStandard",
                        FilePath     = item.TryGetProperty("filePath",     out var fv) ? fv.GetString() ?? "General"         : "General",
                        Description  = item.TryGetProperty("description",  out var dv) ? dv.GetString() ?? string.Empty      : string.Empty,
                        SuggestedFix = item.TryGetProperty("suggestedFix", out var sf) && sf.ValueKind != JsonValueKind.Null ? sf.GetString() : null,
                        LineNumber   = item.TryGetProperty("lineNumber",   out var ln) && ln.ValueKind == JsonValueKind.Number ? ln.GetInt32() : null
                    };

                    issue.Severity = issue.Severity switch
                    {
                        "Error" or "Critical" or "High" => "Critical",
                        "Warning" or "Medium"           => "Warning",
                        "Suggestion" or "Low"           => "Suggestion",
                        _                               => "Info"
                    };
                    issues.Add(issue);
                }
            }
            return (issues, summary);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse AI JSON response");
            return (new List<ReviewIssue>
            {
                new() { Severity = "Info", Category = "CodingStandard", FilePath = "General",
                        Description = "The AI returned an unstructured response.",
                        SuggestedFix = rawJson.Length > 2000 ? rawJson[..2000] + "..." : rawJson }
            }, "AI review completed but response could not be fully parsed.");
        }
    }
}
