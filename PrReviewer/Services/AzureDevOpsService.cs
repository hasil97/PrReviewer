using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using PrReviewer.Models;

namespace PrReviewer.Services;

/// <summary>
/// Fetches pull request data from Azure DevOps using its REST API.
/// Authenticates with a Personal Access Token (PAT) configured in appsettings.json.
/// </summary>
public sealed class AzureDevOpsService : IAzureDevOpsService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _config;
    private readonly ILogger<AzureDevOpsService> _logger;

    // Matches: https://dev.azure.com/{org}/{project}/_git/{repo}/pullrequest/{id}
    private static readonly Regex DevAzureComRegex = new(
        @"https://dev\.azure\.com/(?<org>[^/]+)/(?<project>[^/]+)/_git/(?<repo>[^/]+)/pullrequest/(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Matches: https://{org}.visualstudio.com/{project}/_git/{repo}/pullrequest/{id}
    private static readonly Regex VstsRegex = new(
        @"https://(?<org>[^.]+)\.visualstudio\.com/(?<project>[^/]+)/_git/(?<repo>[^/]+)/pullrequest/(?<id>\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public AzureDevOpsService(
        HttpClient httpClient,
        IConfiguration config,
        ILogger<AzureDevOpsService> logger)
    {
        _httpClient = httpClient;
        _config     = config;
        _logger     = logger;
    }

    // ──────────────────────────────────────────────────────────────────────────
    // URL parsing
    // ──────────────────────────────────────────────────────────────────────────

    public AzurePrUrlComponents? ParsePrUrl(string prUrl)
    {
        if (string.IsNullOrWhiteSpace(prUrl))
            return null;

        prUrl = prUrl.Trim();

        var m = DevAzureComRegex.Match(prUrl) is { Success: true } dm ? dm
              : VstsRegex.Match(prUrl) is { Success: true } vm ? vm
              : null;

        if (m is null)
            return null;

        return new AzurePrUrlComponents
        {
            Organization   = m.Groups["org"].Value,
            Project        = Uri.EscapeDataString(m.Groups["project"].Value),
            RepositoryId   = m.Groups["repo"].Value,
            PullRequestId  = int.Parse(m.Groups["id"].Value)
        };
    }

    // ──────────────────────────────────────────────────────────────────────────
    // PR details
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<PullRequestDetails> GetPullRequestDetailsAsync(AzurePrUrlComponents c)
    {
        var url = $"https://dev.azure.com/{c.Organization}/{c.Project}/_apis/git/repositories/{c.RepositoryId}/pullrequests/{c.PullRequestId}?api-version=7.1";
        _logger.LogInformation("Fetching PR details: {Url}", url);

        var response = await SendAuthorizedAsync(url);
        var json = await EnsureJsonResponseAsync(response, url);

        var sourceBranch = CleanBranchName(json["sourceRefName"]?.Value<string>());
        var targetBranch = CleanBranchName(json["targetRefName"]?.Value<string>());
        
        _logger.LogDebug("Extracted source branch: '{SourceBranch}' (length: {Length})", sourceBranch, sourceBranch.Length);
        _logger.LogDebug("Extracted target branch: '{TargetBranch}' (length: {Length})", targetBranch, targetBranch.Length);

        return new PullRequestDetails
        {
            PullRequestId  = json["pullRequestId"]?.Value<int>() ?? c.PullRequestId,
            Title          = json["title"]?.Value<string>() ?? "(no title)",
            Description    = json["description"]?.Value<string>() ?? string.Empty,
            Status         = json["status"]?.Value<string>() ?? "unknown",
            SourceBranch   = sourceBranch,
            TargetBranch   = targetBranch,
            RepositoryName = json["repository"]?["name"]?.Value<string>() ?? c.RepositoryId,
            CreationDate   = json["creationDate"]?.Value<DateTime>() ?? DateTime.UtcNow,
            WebUrl         = json["url"]?.Value<string>() ?? string.Empty,
            CreatedBy = new PrAuthor
            {
                DisplayName = json["createdBy"]?["displayName"]?.Value<string>() ?? "Unknown",
                UniqueName  = json["createdBy"]?["uniqueName"]?.Value<string>() ?? string.Empty,
                ImageUrl    = json["createdBy"]?["imageUrl"]?.Value<string>() ?? string.Empty
            }
        };
    }

    // ──────────────────────────────────────────────────────────────────────────
    // File diffs
    // ──────────────────────────────────────────────────────────────────────────

    public async Task<List<PrFileChange>> GetPullRequestFileChangesAsync(AzurePrUrlComponents c)
    {
        // 1. Get PR details first to get the source branch
        var prDetails = await GetPullRequestDetailsAsync(c);
        
        // 2. Get the list of iterations to find the latest one
        var iterationsUrl = $"https://dev.azure.com/{c.Organization}/{c.Project}/_apis/git/repositories/{c.RepositoryId}/pullrequests/{c.PullRequestId}/iterations?api-version=7.1";
        var iterResponse  = await SendAuthorizedAsync(iterationsUrl);
        var iterJson       = await EnsureJsonResponseAsync(iterResponse, iterationsUrl);
        var iterations     = iterJson["value"] as JArray ?? new JArray();
        var lastIter       = iterations.Count > 0 ? iterations[^1] : null;
        var latestIterId   = lastIter?["id"]?.Value<int>() ?? 1;

        // 3. Get the changes for that iteration
        var changesUrl = $"https://dev.azure.com/{c.Organization}/{c.Project}/_apis/git/repositories/{c.RepositoryId}/pullrequests/{c.PullRequestId}/iterations/{latestIterId}/changes?api-version=7.1";
        var changesResp = await SendAuthorizedAsync(changesUrl);
        var changesJson = await EnsureJsonResponseAsync(changesResp, changesUrl);
        var changeItems = changesJson["changeEntries"] as JArray ?? new JArray();

        var fileChanges = new List<PrFileChange>();
        var tasks       = changeItems.Select(item => FetchFileDiffAsync(c, item, latestIterId, prDetails.SourceBranch)).ToArray();
        var results     = await Task.WhenAll(tasks);

        fileChanges.AddRange(results.Where(r => r is not null).Select(r => r!));
        return fileChanges;
    }

    private async Task<PrFileChange?> FetchFileDiffAsync(AzurePrUrlComponents c, JToken item, int iterationId, string sourceBranch)
    {
        try
        {
            var changeType = item["changeType"]?.Value<string>() ?? "edit";
            var path       = item["item"]?["path"]?.Value<string>() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(path))
                return null;

            // Skip binary / non-code files
            if (IsBinaryExtension(path))
                return new PrFileChange
                {
                    FilePath   = path,
                    ChangeType = changeType,
                    DiffContent = "[Binary file – diff not shown]"
                };

            // Fetch the diff for this specific file using the source branch
            var encodedPath = Uri.EscapeDataString(path.TrimStart('/'));
            // Ensure branch name is clean (trim any whitespace)
            var cleanBranch = sourceBranch.Trim();
            var fullRefPath = $"refs/heads/{cleanBranch}";

            var fileContentUrl = $"https://dev.azure.com/{c.Organization}/{c.Project}/_apis/git/repositories/{c.RepositoryId}/items?path={encodedPath}&api-version=7.1&versionDescriptor.version={Uri.EscapeDataString(cleanBranch)}&versionDescriptor.versionType=branch";

            _logger.LogDebug("Fetching file content from: {Url}", fileContentUrl);

            string diffContent;
            try
            {
                var contentResp = await SendAuthorizedAsync(fileContentUrl);
                if (contentResp.IsSuccessStatusCode)
                {
                    diffContent = await contentResp.Content.ReadAsStringAsync();
                    // Truncate very large files to stay within token limits
                    if (diffContent.Length > 8000)
                        diffContent = diffContent[..8000] + "\n... [truncated for review]";
                }
                else
                {
                    var errorBody = await contentResp.Content.ReadAsStringAsync();
                    _logger.LogWarning(
                        "Failed to fetch file content for {FilePath} on branch {Branch}. Status: {StatusCode}. Response: {Response}",
                        path,
                        cleanBranch,
                        contentResp.StatusCode,
                        errorBody[..Math.Min(500, errorBody.Length)]);
                    
                    diffContent = contentResp.StatusCode switch
                    {
                        System.Net.HttpStatusCode.Forbidden => 
                            "[Content unavailable - Access denied. Verify PAT has 'Code (Read)' scope and project visibility allows access]",
                        System.Net.HttpStatusCode.NotFound => 
                            "[File not found - may have been deleted, path incorrect, or branch does not exist]",
                        System.Net.HttpStatusCode.Unauthorized => 
                            "[Content unavailable - PAT is invalid or expired]",
                        _ => 
                            $"[Content unavailable – HTTP {(int)contentResp.StatusCode}]"
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Exception while fetching file content for {FilePath} on branch {Branch}", path, cleanBranch);
                diffContent = "[Content unavailable]";
            }

            return new PrFileChange
            {
                FilePath    = path,
                ChangeType  = changeType,
                DiffContent = diffContent
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to fetch diff for a file in PR {PrId}", c.PullRequestId);
            return null;
        }
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helpers
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads the response body, checks it is JSON, and parses it.
    /// Throws a clear <see cref="InvalidOperationException"/> when the server
    /// returns HTML (e.g. a login page due to an invalid/missing PAT) or a
    /// non-success HTTP status code.
    /// </summary>
    private async Task<JObject> EnsureJsonResponseAsync(HttpResponseMessage response, string url)
    {
        var body = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            var hint = response.StatusCode switch
            {
                System.Net.HttpStatusCode.Unauthorized  => "The Personal Access Token is missing or invalid. Generate a PAT at https://dev.azure.com → User Settings → Personal access tokens and add it to appsettings.json under AzureDevOps:PersonalAccessToken.",
                System.Net.HttpStatusCode.Forbidden     => "Access denied. Make sure the PAT has 'Code (Read)' and 'Pull Request Threads (Read)' scopes for this organisation.",
                System.Net.HttpStatusCode.NotFound      => "The pull request or repository was not found. Double-check the URL.",
                _                                       => $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}."
            };
            throw new InvalidOperationException($"Azure DevOps API request failed ({(int)response.StatusCode}) for {url}.\n{hint}\n\nResponse body: {body[..Math.Min(500, body.Length)]}");
        }

        // If the response starts with '<' it is HTML – typically a sign-in redirect
        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('<'))
            throw new InvalidOperationException(
                $"Azure DevOps returned an HTML page instead of JSON for {url}.\n" +
                "This usually means the Personal Access Token is missing or has expired.\n" +
                "Please set AzureDevOps:PersonalAccessToken in appsettings.json.\n" +
                "Generate a PAT at: https://dev.azure.com → User Settings → Personal access tokens");

        try
        {
            return JObject.Parse(body);
        }
        catch (Newtonsoft.Json.JsonReaderException ex)
        {
            throw new InvalidOperationException(
                $"Failed to parse the Azure DevOps API response as JSON for {url}.\nRaw response (first 500 chars): {body[..Math.Min(500, body.Length)]}", ex);
        }
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);

        var pat = _config["AzureDevOps:PersonalAccessToken"];
        if (!string.IsNullOrWhiteSpace(pat) && !pat.StartsWith("YOUR_"))
        {
            var token = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{pat}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        else
        {
            throw new InvalidOperationException(
                "No Personal Access Token configured. Please add your PAT to appsettings.json under \"AzureDevOps:PersonalAccessToken\".\n" +
                "Generate a PAT at: https://dev.azure.com → User Settings → Personal access tokens");
        }

        request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
        return await _httpClient.SendAsync(request);
    }

    // Cache regex for whitespace removal
    private static readonly System.Text.RegularExpressions.Regex WhitespaceRegex = 
        new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string CleanBranchName(string? refName)
    {
        if (string.IsNullOrEmpty(refName))
            return string.Empty;
        
        // Step 1: Trim edges
        var cleaned = refName.Trim();
        
        // Step 2: Remove refs/heads/ prefix
        if (cleaned.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned["refs/heads/".Length..];
        
        // Step 3: Remove all remaining whitespace (handles non-breaking spaces, tabs, etc.)
        cleaned = WhitespaceRegex.Replace(cleaned, string.Empty);
        
        return cleaned;
    }

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".svg",
        ".pdf", ".zip", ".tar", ".gz", ".exe", ".dll", ".bin",
        ".mp3", ".mp4", ".avi", ".mov", ".woff", ".woff2", ".ttf"
    };

    private static bool IsBinaryExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && BinaryExtensions.Contains(ext);
    }
}
