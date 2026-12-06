using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Vigie.App.Services;

/// <summary>
/// Microsoft licenses the DiskSpd binaries for use, not redistribution. Vigie therefore fetches the official release itself,
/// only after the user agrees, and keeps it only if its SHA-256 matches the pinned value.
/// </summary>
public static class DiskSpdDownloader
{
    public const string Url = "https://github.com/microsoft/diskspd/releases/download/v2.3/DiskSpd.ZIP";
    public const string Sha256 = "18609981E8B04B4F645F1FD182AD0541615FE71722DE36A9A933C54F747218A3";
    public const string Size = "3,4 Mo";

    public static async Task<string> DownloadAsync(string toolsFolder, CancellationToken ct)
    {
        Directory.CreateDirectory(toolsFolder);
        var zip = Path.Combine(toolsFolder, "DiskSpd.zip");
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
        {
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Vigie/1.0");
            await using var source = await http.GetStreamAsync(Url, ct);
            await using var target = File.Create(zip);
            await source.CopyToAsync(target, ct);
        }

        try
        {
            string actual;
            await using (var f = File.OpenRead(zip))
            {
                actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct));
            }

            if (!actual.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Empreinte SHA-256 de DiskSpd inattendue : fichier rejeté.");
            }

            using var archive = ZipFile.OpenRead(zip);
            var exe = archive.GetEntry("amd64/diskspd.exe") ?? throw new InvalidDataException("diskspd.exe absent de l'archive officielle.");
            var path = Path.Combine(toolsFolder, "diskspd.exe");
            exe.ExtractToFile(path, true);
            archive.GetEntry("EULA")?.ExtractToFile(Path.Combine(toolsFolder, "DiskSpd-EULA.txt"), true);
            return path;
        }
        finally
        {
            File.Delete(zip);
        }
    }
}
