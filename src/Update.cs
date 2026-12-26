// Built-in update: asks GitHub for the newest release, and on request downloads its installer,
// checks it against the SHA-256 GitHub publishes for it, and runs it. Nothing about the user is sent.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace Pd200x;

sealed record Release(Version Version, string Url, long Size, string Sha256);

static class Update
{
    public const string Repository = "danono-studio/Danono-Mic";
    const string Prefix = "Danono_Mic_Setup_";

    public static Version Current
    {
        get
        {
            var v = typeof(Update).Assembly.GetName().Version!;
            return new Version(v.Major, v.Minor, v.Build);
        }
    }

    static string DownloadFolder => Path.Combine(Path.GetTempPath(), "DanonoMicUpdate");

    /// Deletes installers that have done their job: this version and older. A newer one may still be in use.
    public static void Cleanup(string? folder = null, Version? current = null)
    {
        try
        {
            foreach (var path in Directory.GetFiles(folder ?? DownloadFolder, Prefix + "*.exe"))
            {
                if (!Version.TryParse(Path.GetFileNameWithoutExtension(path)[Prefix.Length..], out var version)
                    || version > (current ?? Current)) continue;
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still running; next start
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // nothing downloaded yet
    }

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Danono-Mic");
        return http;
    }

    /// The newer release if there is one, and a line describing the state either way.
    public static async Task<(Release? Release, string Status)> Check(string repository = Repository,
        string prefix = Prefix, Version? current = null)
    {
        try
        {
            using var http = Client();
            using var response = await http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest");
            if (response.StatusCode == HttpStatusCode.NotFound) return (null, "目前還沒有發佈任何版本");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = json.RootElement;
            if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version) || version.Build < 0)
                return (null, "無法讀取版本號");
            if (version <= (current ?? Current)) return (null, "已是最新版本");

            var name = prefix + version + ".exe";
            var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == name);
            if (asset.ValueKind != JsonValueKind.Object) return (null, $"新版 {version} 沒有附安裝檔");
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            if (!url.StartsWith($"https://github.com/{repository}/releases/download/", StringComparison.OrdinalIgnoreCase)
                || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                return (null, $"新版 {version} 無法驗證，請到 GitHub 手動下載");
            return (new Release(version, url, asset.GetProperty("size").GetInt64(), digest[7..]), $"有新版本 {version}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
                                      or System.Collections.Generic.KeyNotFoundException)
        {
            return (null, "檢查更新失敗，請確認網路連線");
        }
    }

    /// Returns the path of the verified installer. Throws if it cannot be downloaded or does not match.
    public static async Task<string> Download(Release release, Action<int> percent)
    {
        if (release.Size is <= 0 or > 300_000_000) throw new InvalidDataException("安裝檔大小不合理");
        var folder = DownloadFolder;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Prefix + release.Version + ".exe");

        using var http = Client();
        using var response = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var from = await response.Content.ReadAsStreamAsync())
        await using (var to = File.Create(path))
        {
            var buffer = new byte[1 << 16];
            long done = 0;
            for (int n; (n = await from.ReadAsync(buffer)) > 0;)
            {
                if ((done += n) > release.Size) break;
                hash.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n));
                percent((int)(done * 100 / release.Size));
            }
        }
        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(path);
            throw new InvalidDataException("下載的檔案和 GitHub 上的不一致，已刪除");
        }
        return path;
    }

    /// The installer closes this program, replaces it and starts it again.
    public static void Install(string setup) =>
        Process.Start(new ProcessStartInfo(setup, "/SILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1") { UseShellExecute = false })?.Dispose();
}
