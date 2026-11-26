using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace NmTputty.Core.Services;

public enum UpdateCheckStatus { Current, Available, NoRelease, Failed }
public sealed record UpdateCheckResult(UpdateCheckStatus Status, string Message, Uri? ReleaseUrl = null);

public sealed class ReleaseUpdateChecker(HttpClient client)
{
    public const int MaximumResponseBytes = 256 * 1024;
    private const string Repository = "themuddfamily/nmtputty";

    public async Task<UpdateCheckResult> CheckAsync(Version current, CancellationToken cancellationToken = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd($"NMT-PuTTY/{current}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new(UpdateCheckStatus.NoRelease, "No public release is available from this repository.");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return new(UpdateCheckStatus.Failed, "GitHub is limiting update requests. Try again later.");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaximumResponseBytes) throw new InvalidDataException("The release response was too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int length;
            while ((length = await stream.ReadAsync(chunk, deadline.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + length > MaximumResponseBytes) throw new InvalidDataException("The release response was too large.");
                buffer.Write(chunk, 0, length);
            }
            using var json = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
            var root = json.RootElement;
            if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
                throw new InvalidDataException("The release response was not a stable published release.");
            var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
                throw new InvalidDataException("The release version could not be understood.");
            var urlText = root.GetProperty("html_url").GetString();
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                !url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || !url.IsDefaultPort || !string.IsNullOrEmpty(url.UserInfo) ||
                !url.AbsolutePath.StartsWith($"/{Repository}/releases/tag/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The release link was not a repository release page.");
            return Normalize(latest) > Normalize(current)
                ? new(UpdateCheckStatus.Available, $"Version {latest} is available. You have {current}.", url)
                : new(UpdateCheckStatus.Current, $"You have version {current}. The latest stable release is {latest}.", url);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new(UpdateCheckStatus.Failed, "The update check timed out. Try again later."); }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return new(UpdateCheckStatus.Failed, "Could not check for updates. " + exception.Message); }
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
}
