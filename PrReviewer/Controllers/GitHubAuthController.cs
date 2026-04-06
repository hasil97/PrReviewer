using Microsoft.AspNetCore.Mvc;
using System.Net.Http.Headers;
using System.Text.Json;

namespace PrReviewer.Controllers;

/// <summary>
/// Handles the GitHub OAuth flow for Copilot API access.
/// Flow: Sign In → GitHub authorises → callback here → store token in session.
/// </summary>
[Route("[controller]/[action]")]
public class GitHubAuthController : Controller
{
    private readonly IConfiguration _config;
    private readonly HttpClient _httpClient;
    private readonly ILogger<GitHubAuthController> _logger;

    public GitHubAuthController(
        IConfiguration config,
        IHttpClientFactory httpClientFactory,
        ILogger<GitHubAuthController> logger)
    {
        _config     = config;
        _httpClient = httpClientFactory.CreateClient();
        _logger     = logger;
    }

    /// <summary>Redirect the user to GitHub to start OAuth flow.</summary>
    [HttpGet]
    public IActionResult Login(string? returnUrl = "/")
    {
        HttpContext.Session.SetString("GitHubReturnUrl", returnUrl ?? "/");

        var clientId    = _config["GitHub:ClientId"];
        var redirectUri = Url.ActionLink("Callback", "GitHubAuth");
        var scope       = "copilot"; // Minimum scope for Copilot API

        var url = $"https://github.com/login/oauth/authorize?client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirectUri!)}&scope={scope}";
        return Redirect(url);
    }

    /// <summary>GitHub redirects back here with a code — exchange it for a token.</summary>
    [HttpGet]
    public async Task<IActionResult> Callback(string code, string? state)
    {
        var clientId     = _config["GitHub:ClientId"]     ?? throw new InvalidOperationException("GitHub:ClientId not configured.");
        var clientSecret = _config["GitHub:ClientSecret"] ?? throw new InvalidOperationException("GitHub:ClientSecret not configured.");
        var redirectUri  = Url.ActionLink("Callback", "GitHubAuth")!;

        // Exchange code for access token
        var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token");
        tokenRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"]     = clientId,
            ["client_secret"] = clientSecret,
            ["code"]          = code,
            ["redirect_uri"]  = redirectUri
        });
        tokenRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var tokenResponse = await _httpClient.SendAsync(tokenRequest);
        var tokenBody     = await tokenResponse.Content.ReadAsStringAsync();

        string? accessToken = null;
        try
        {
            using var doc = JsonDocument.Parse(tokenBody);
            accessToken   = doc.RootElement.GetProperty("access_token").GetString();
        }
        catch
        {
            _logger.LogError("Failed to parse GitHub token response: {Body}", tokenBody);
            return RedirectToPage("/Index", new { error = "GitHub authentication failed. Could not parse token response." });
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            var errorDesc = ExtractJsonString(tokenBody, "error_description") ?? tokenBody;
            return RedirectToPage("/Index", new { error = $"GitHub authentication failed: {errorDesc}" });
        }

        // Fetch GitHub username for display
        var userRequest = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
        userRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        userRequest.Headers.Add("User-Agent", "PR-AI-Reviewer");
        var userResp = await _httpClient.SendAsync(userRequest);
        var userBody = await userResp.Content.ReadAsStringAsync();
        var login    = ExtractJsonString(userBody, "login") ?? "GitHub User";
        var avatar   = ExtractJsonString(userBody, "avatar_url") ?? string.Empty;

        // Store in session
        HttpContext.Session.SetString("GitHubAccessToken", accessToken);
        HttpContext.Session.SetString("GitHubLogin",       login);
        HttpContext.Session.SetString("GitHubAvatarUrl",   avatar);

        _logger.LogInformation("GitHub login successful for user {Login}", login);

        var returnUrl = HttpContext.Session.GetString("GitHubReturnUrl") ?? "/";
        return Redirect(returnUrl);
    }

    [HttpGet]
    public IActionResult Logout()
    {
        HttpContext.Session.Remove("GitHubAccessToken");
        HttpContext.Session.Remove("GitHubLogin");
        HttpContext.Session.Remove("GitHubAvatarUrl");
        return RedirectToPage("/Index");
    }

    private static string? ExtractJsonString(string json, string key)
    {
        try { using var d = JsonDocument.Parse(json); return d.RootElement.GetProperty(key).GetString(); }
        catch { return null; }
    }
}
