using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SerialX.App.Services;

/// <summary>更新源：GitHub 或 CNB。</summary>
public enum UpdateFeed
{
    GitHub,
    Cnb,
}

/// <summary>一次更新检查结果。</summary>
public sealed record UpdateResult(string? Version, string? Error)
{
    /// <summary>是否检查成功且远端版本高于当前版本。</summary>
    public bool IsNewerThan(string current) =>
        Version is not null && Compare(Version, current) > 0;

    private static int Compare(string a, string b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        if (pa is null || pb is null) return 0;
        for (var i = 0; i < 3; i++)
        {
            if (pa[i] != pb[i]) return pa[i] > pb[i] ? 1 : -1;
        }
        return 0;
    }

    private static int[]? Parse(string version)
    {
        var parts = version.TrimStart('v').Split('.');
        if (parts.Length is < 1 or > 3) return null;
        var result = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out result[i]) || result[i] < 0) return null;
        }
        return result;
    }
}

/// <summary>
/// 只读检查远端最新 Release 版本，不下载或替换运行程序（参照 motty 的 update 包）。
/// GitHub 用公开 Release API，CNB 用免登录的 releases/latest 307 重定向；两端均由同一 tag 发布，版本一致。
/// </summary>
public static class UpdateService
{
    private const string GitHubLatest = "https://api.github.com/repos/iaoexl/SerialX/releases/latest";
    private const string CnbLatest = "https://cnb.cool/iaoexl/techtest/SerialX/-/releases/latest";
    private const string GitHubReleases = "https://github.com/iaoexl/SerialX/releases";
    private const string CnbReleases = "https://cnb.cool/iaoexl/techtest/SerialX/-/releases";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    /// <summary>返回所选源的发布页地址。</summary>
    public static string ReleaseUrl(UpdateFeed source) =>
        source == UpdateFeed.Cnb ? CnbReleases : GitHubReleases;

    /// <summary>查询所选源的最新版本号；失败时返回带错误说明的结果。</summary>
    public static async Task<UpdateResult> CheckAsync(UpdateFeed source)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = Timeout };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SerialX", BuildStamp.Version));

            var version = source == UpdateFeed.Cnb
                ? await CheckCnbAsync(client)
                : await CheckGitHubAsync(client);

            if (string.IsNullOrEmpty(version))
                return new UpdateResult(null, "未解析到有效版本号");
            return new UpdateResult(version.TrimStart('v'), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new UpdateResult(null, $"检查失败：{ex.Message}");
        }
    }

    private static async Task<string?> CheckGitHubAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, GitHubLatest);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
    }

    private static async Task<string?> CheckCnbAsync(HttpClient client)
    {
        using var response = await client.GetAsync(CnbLatest);
        // CNB 的 releases/latest 以 307 重定向到 /releases/tag/<version>，免登录。
        if (response.StatusCode is not (HttpStatusCode.TemporaryRedirect or HttpStatusCode.Found or HttpStatusCode.MovedPermanently))
            return null;
        var location = response.Headers.Location?.ToString() ?? string.Empty;
        var match = Regex.Match(location, @"/releases/tag/([^/?#]+)");
        return match.Success ? match.Groups[1].Value : null;
    }
}
