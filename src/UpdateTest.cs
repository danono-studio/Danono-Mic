// Developer check (--updatetest <log> <file>): reads GitHub releases, and downloads <file> from a local
// server to check that a matching download is accepted and a tampered one is refused. Installs nothing.
using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Pd200x;

static class UpdateTest
{
    public static int Run(string logPath, string file)
    {
        var log = new StringBuilder();
        int failed = 0;
        void Result(bool ok, string text)
        {
            if (!ok) failed++;
            log.AppendLine((ok ? "OK   " : "FAIL ") + text);
        }

        async Task Body()
        {
            var own = await Update.Check();
            Result(own.Release == null, $"own repository ({Update.Repository}): {own.Status}");

            var other = await Update.Check("danono-studio/RGB-LazyHub", "RGB_Hub_Setup_", new Version(0, 0, 0));
            Result(other.Release is { Sha256.Length: 64, Size: > 0 }, $"a published release is found and verifiable: {other.Status}");
            var same = await Update.Check("danono-studio/RGB-LazyHub", "RGB_Hub_Setup_", new Version(99, 0, 0));
            Result(same.Release == null && same.Status == "已是最新版本", "no older release is offered");

            var bytes = File.ReadAllBytes(file);
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            using var server = new HttpListener();
            server.Prefixes.Add("http://localhost:47613/");
            server.Start();
            _ = Task.Run(async () =>
            {
                while (server.IsListening)
                {
                    try
                    {
                        var context = await server.GetContextAsync();
                        context.Response.ContentLength64 = bytes.Length;
                        await context.Response.OutputStream.WriteAsync(bytes);
                        context.Response.Close();
                    }
                    catch (Exception) { /* the client stopped early, or the server closed */ }
                }
            });

            var release = new Release(new Version(9, 9, 9), "http://localhost:47613/setup.exe", bytes.Length, sha);
            int last = 0;
            var path = await Update.Download(release, p => last = p);
            Result(last == 100 && new FileInfo(path).Length == bytes.Length, "matching download accepted");
            File.Delete(path);

            foreach (var (bad, what) in new[]
                     {
                         (release with { Sha256 = new string('0', 64) }, "wrong SHA-256"),
                         (release with { Size = bytes.Length - 1 }, "longer than announced"),
                     })
            {
                try { await Update.Download(bad, _ => { }); Result(false, what + " was accepted"); }
                catch (InvalidDataException) { Result(!File.Exists(path), what + " refused and deleted"); }
            }
            server.Stop();
        }

        try { Body().GetAwaiter().GetResult(); }
        catch (Exception e) { Result(false, e.ToString()); }
        File.WriteAllText(logPath, log.ToString());
        return failed == 0 ? 0 : 1;
    }
}
