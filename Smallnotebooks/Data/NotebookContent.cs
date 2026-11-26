using System.Text;
using System.Text.RegularExpressions;
using Smallnotebooks.Auth;

namespace Smallnotebooks.Data;

public static class NotebookContent
{
    // Inline images from the old format. They are moved to the blob store on
    // the first save/migration so the notebook JSON stays small.
    private static readonly Regex InlineImage = new(
        @"data:image/(?:png|jpe?g|webp);base64,[A-Za-z0-9+/=]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FileUrl = new(
        @"/api/files/(?<id>[0-9a-f]{32})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IEnumerable<string> FileIds(string? json)
    {
        if (string.IsNullOrEmpty(json)) yield break;

        foreach (Match match in FileUrl.Matches(json))
            yield return match.Groups["id"].Value.ToLowerInvariant();
    }

    public static async Task<string> MigrateInlineImagesAsync(
        string json,
        AppUser user,
        FileStore files,
        CancellationToken ct = default)
    {
        var matches = InlineImage.Matches(json);
        if (matches.Count == 0) return json;

        var uploaded = new Dictionary<string, string?>(StringComparer.Ordinal);
        var sb = new StringBuilder(json.Length);
        var last = 0;

        foreach (Match match in matches)
        {
            ct.ThrowIfCancellationRequested();

            sb.Append(json, last, match.Index - last);

            if (!uploaded.TryGetValue(match.Value, out var url))
            {
                url = await files.SaveDataUrlAsync(user, match.Value, ct);
                uploaded[match.Value] = url;
            }

            sb.Append(url ?? match.Value);
            last = match.Index + match.Length;
        }

        sb.Append(json, last, json.Length - last);
        return sb.ToString();
    }
}
