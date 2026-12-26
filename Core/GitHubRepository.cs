using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

public sealed class GitHubRepository
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly string repository;
    private readonly string token;

    public GitHubRepository(string repository, string token)
    {
        if (!Regex.IsMatch(repository, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*/[A-Za-z0-9_][A-Za-z0-9_.-]*$"))
            throw new ArgumentException("Enter a GitHub repository as owner/name.");
        this.repository = repository;
        this.token = token;
    }

    public Task<JsonNode?> RunsAsync(string branch, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, "/actions/runs?per_page=30" +
            (branch.Length == 0 ? "" : "&branch=" + Uri.EscapeDataString(branch)), null, cancellationToken);

    public Task<JsonNode?> WorkflowsAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, "/actions/workflows", null, cancellationToken);

    public Task<JsonNode?> PullRequestsAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, "/pulls?state=open&per_page=20", null, cancellationToken);

    public Task<JsonNode?> ChangeRunAsync(long id, string operation, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        var endpoint = operation switch
        {
            "Rerun workflow" => "rerun",
            "Rerun failed jobs" => "rerun-failed-jobs",
            "Cancel workflow" => "cancel",
            _ => throw new ArgumentException("Unknown workflow operation.")
        };
        return SendAsync(HttpMethod.Post, $"/actions/runs/{id}/{endpoint}", null, cancellationToken);
    }

    public Task<JsonNode?> DispatchAsync(long id, string branch, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        return SendAsync(HttpMethod.Post, $"/actions/workflows/{id}/dispatches",
            new { @ref = Reference(branch) }, cancellationToken);
    }

    public Task<JsonNode?> CreatePullRequestAsync(string title, string head, string target, string body, bool draft, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 250)
            throw new ArgumentException("Enter a pull request title up to 250 characters.");
        return SendAsync(HttpMethod.Post, "/pulls", new { title, head = Reference(head), @base = Reference(target), body, draft }, cancellationToken);
    }

    public Task<JsonNode?> ReviewAsync(long number, string decision, string body, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        if (decision is not ("APPROVE" or "REQUEST_CHANGES" or "COMMENT") ||
            decision != "APPROVE" && string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Choose a review decision and enter a comment when required.");
        return SendAsync(HttpMethod.Post, $"/pulls/{number}/reviews", new { @event = decision, body }, cancellationToken);
    }

    public Task<JsonNode?> MergeAsync(long number, string method, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        if (method is not ("merge" or "squash" or "rebase"))
            throw new ArgumentException("Choose merge, squash, or rebase.");
        return SendAsync(HttpMethod.Put, $"/pulls/{number}/merge", new { merge_method = method }, cancellationToken);
    }

    public Task<JsonNode?> ReleaseAsync(string tag, string title, string notes, bool prerelease, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, "/releases", new { tag_name = Reference(tag), name = title, body = notes, prerelease }, cancellationToken);

    internal static bool IsReference(string value) =>
        Regex.IsMatch(value, @"^[A-Za-z0-9_][A-Za-z0-9_./@+-]{0,198}$") && !value.Contains("..");

    private static string Reference(string value) =>
        IsReference(value) ? value
            : throw new ArgumentException("Enter a valid branch or tag.");

    private async Task<JsonNode?> SendAsync(HttpMethod method, string endpoint, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, $"https://api.github.com/repos/{repository}{endpoint}");
        request.Headers.UserAgent.ParseAdd("ProdKeeper/1.0");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (token.Length != 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await Http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent ||
            response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
            return null;
        return await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);
    }
}
