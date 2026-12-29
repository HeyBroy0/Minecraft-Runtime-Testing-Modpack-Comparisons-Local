using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MCBench.Services;

/// <summary>Downloads YAML instructions only from a raw GitHub URL pinned to a full commit SHA.</summary>
public sealed class GitHubPlanService(PortablePaths paths)
{
    private const int MaximumPlanBytes = 1024 * 1024;
    private static readonly Regex CommitPattern = new("^[0-9a-fA-F]{40}$", RegexOptions.Compiled);
    private static readonly HttpClient Client = CreateClient();

    public async Task<(string LocalPath, string CommitSha, string Sha256)> FetchPinnedPlanAsync(
        string rawUrl,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidDataException("Use a direct https://raw.githubusercontent.com/owner/repository/<full-commit-sha>/path.yaml URL.");

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 || !CommitPattern.IsMatch(segments[2]))
            throw new InvalidDataException("The repository instructions URL must contain a full 40-character commit SHA, not a branch name or tag.");

        var extension = Path.GetExtension(segments[^1]);
        if (!extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".yml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Repository benchmark instructions must be a .yaml or .yml file.");

        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumPlanBytes)
            throw new InvalidDataException("Repository plan exceeds the 1 MiB safety limit.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > MaximumPlanBytes)
                throw new InvalidDataException("Repository plan exceeds the 1 MiB safety limit.");
            output.Write(buffer, 0, read);
        }

        var bytes = output.ToArray();
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("Repository plan is empty.");

        var commitSha = segments[2].ToLowerInvariant();
        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var safeName = Regex.Replace(Path.GetFileName(uri.AbsolutePath), @"[^A-Za-z0-9._-]", "_");
        var fileName = $"{Path.GetFileNameWithoutExtension(safeName)}-{commitSha[..8]}{extension.ToLowerInvariant()}";
        var destination = Path.Combine(paths.PlansDirectory, fileName);
        if (File.Exists(destination))
            destination = Path.Combine(paths.PlansDirectory, $"{Path.GetFileNameWithoutExtension(fileName)}-{Guid.NewGuid():N}{extension}");

        await File.WriteAllBytesAsync(destination, bytes, cancellationToken);
        var sourcePath = destination + ".source.json";
        await File.WriteAllTextAsync(sourcePath, JsonSerializer.Serialize(new
        {
            sourceUrl = uri.AbsoluteUri,
            commitSha,
            sha256,
            fetchedUtc = DateTimeOffset.UtcNow
        }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);

        return (destination, commitSha, sha256);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MCBench/0.2 (+https://github.com/HeyBroy0/Minecraft-Runtime-Testing-Modpack-Comparisons-Local)");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/plain");
        return client;
    }
}
