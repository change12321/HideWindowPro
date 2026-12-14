using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace HideWindowPro.Services;

internal static class ReleaseCheck
{
    internal const string Project = "https://github.com/change12321/baibaiwin";
    internal static readonly Version Current = new(typeof(ReleaseCheck).Assembly.GetName().Version!.ToString(3));
    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30)
        }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 524288 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"baibaiwin/{Current}");
        return client;
    });

    internal static async Task<Version> QueryAsync(CancellationToken token)
    {
        const string endpoint = "https://api.github.com/repos/change12321/baibaiwin/releases/latest";
        var data = await Client.Value.GetByteArrayAsync(endpoint, token).ConfigureAwait(false);
        return Parse(data);
    }

    internal static Version Parse(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False &&
            root.TryGetProperty("tag_name", out var tag) && tag.ValueKind == JsonValueKind.String)
        {
            string text = tag.GetString()!;
            if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
            if (Version.TryParse(text, out var v) && v.Build >= 0 && v.Revision < 0 && v.ToString() == text)
                return v;
        }
        throw new InvalidDataException();
    }
}
