using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Vigie.App.Services;

public sealed record UpdateInfo(Version Version, bool IsNewer, string InstallerName, Uri InstallerUrl, Uri ChecksumsUrl, string? Notes);

/// <summary>
/// Looks for a newer release on the project's GitHub page. The installer is accepted only from the project's own release
/// download URLs and only when its SHA-256 matches the SHA256SUMS.txt published with the same release.
/// </summary>
public static class UpdateService
{
    public const string Owner = "ethn924";
    public const string Repository = "Vigie";
    public const string ProjectUrl = $"https://github.com/{Owner}/{Repository}";
    public const string ChecksumsName = "SHA256SUMS.txt";

    private static readonly string DownloadPrefix = $"https://github.com/{Owner}/{Repository}/releases/download/";

    private static readonly HttpClient Http = CreateClient();

    public static Version Current { get; } = ParseVersion(
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion) ?? new Version(0, 0, 0);

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Vigie-Updater/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    internal static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var core = text.Trim().TrimStart('v', 'V').Split('+', '-')[0];
        return Version.TryParse(core, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Owner}/{Repository}/releases/latest", ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        if (ParseVersion(root.GetProperty("tag_name").GetString()) is not { } version)
        {
            throw new InvalidDataException("Numéro de version illisible dans la publication.");
        }

        Uri? installer = null;
        Uri? sums = null;
        string? installerName = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? string.Empty;
            var url = a.GetProperty("browser_download_url").GetString() ?? string.Empty;
            if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (name.Equals(ChecksumsName, StringComparison.OrdinalIgnoreCase))
            {
                sums = new Uri(url);
            }
            else if (name.StartsWith("Vigie-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                installer = new Uri(url);
                installerName = name;
            }
        }

        if (installer is null || sums is null || installerName is null)
        {
            throw new InvalidDataException("La publication ne contient pas d'installateur accompagné de son empreinte SHA-256.");
        }

        var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
        return new UpdateInfo(version, version > Current, installerName, installer, sums, notes);
    }

    /// <summary>Downloads the installer and its checksum list; deletes the file and throws when the hash does not match.</summary>
    public static async Task<string> DownloadVerifiedAsync(UpdateInfo update, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var sums = await Http.GetStringAsync(update.ChecksumsUrl, ct).ConfigureAwait(false);
        var expected = ExpectedHash(sums, update.InstallerName) ?? throw new InvalidDataException("Empreinte de l'installateur absente de " + ChecksumsName + ".");

        var path = Path.Combine(folder, update.InstallerName);
        await using (var source = await Http.GetStreamAsync(update.InstallerUrl, ct).ConfigureAwait(false))
        await using (var target = File.Create(path))
        {
            await source.CopyToAsync(target, ct).ConfigureAwait(false);
        }

        string actual;
        await using (var file = File.OpenRead(path))
        {
            actual = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        }

        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidDataException("L'empreinte SHA-256 du fichier téléchargé ne correspond pas : fichier supprimé, rien n'a été installé.");
        }

        return path;
    }

    /// <summary>Reads "hash  name" or "hash *name" lines (sha256sum format).</summary>
    internal static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0].Length == 64 && parts[1].TrimStart('*').Trim().Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }
}
