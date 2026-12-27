using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Matou
{
    // No real HTTP, registry access, tray or installer execution.
    internal static class ReleaseUpdatesTest
    {
        static readonly Version Current = new Version(2, 0, 0, 0);
        const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1/file?token=fixture";
        static readonly string Placeholder = "sha256:" + new string('0', 64);
        static int tested;

        sealed class FakeGithub : HttpMessageHandler
        {
            internal readonly Queue<HttpResponseMessage> Replies = new Queue<HttpResponseMessage>();
            internal readonly List<string> Urls = new List<string>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
            {
                if (request.Method != HttpMethod.Get || request.Content != null) throw new Exception("Unexpected upload.");
                Urls.Add(request.RequestUri.AbsoluteUri);
                return Task.FromResult(Replies.Dequeue());
            }

            internal void Redirect(string url)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri(url, UriKind.RelativeOrAbsolute);
                Replies.Enqueue(response);
            }

            internal void Content(HttpContent data)
            {
                Replies.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = data });
            }
        }

        static string Json(string tag = "v2.1", int size = 123, string hash = null)
        {
            return new JavaScriptSerializer().Serialize(new {
                tag_name = tag, draft = false, prerelease = false,
                assets = new object[] {
                    new { name = "notes.md" },
                    new { name = "Setup.exe", state = "uploaded", size, digest = hash ?? Placeholder,
                          browser_download_url = ReleaseAsset.DownloadRoot + tag + "/Setup.exe" }
                }
            });
        }

        static void Assert(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            ++tested;
        }

        static void Reject(Action operation, string name)
        {
            try { operation(); }
            catch (InvalidDataException) { ++tested; return; }
            throw new Exception("Accepted " + name);
        }

        static void CheckMetadata()
        {
            var info = ReleaseAsset.Parse(Json(), Current);
            Assert(info.Tag == "v2.1" && info.Version.Equals(new Version("2.1.0.0")), "normalize version");
            Assert(ReleaseAsset.Parse(Json("2.0.0"), Current) == null, "same patch");
            Assert(ReleaseAsset.Parse(Json("v2.0.1"), Current) != null, "patch");
            Assert(ReleaseAsset.Parse(Json("v1.9.99"), Current) == null, "downgrade");
            Assert(ReleaseAsset.Parse(Json("2.10"), new Version("2.9.0.0")) != null, "numeric order");
            foreach (string tag in new[] { "", "v2", "v3.2.1-beta", "v3.2.1.0", "v3.0+1", "vv3.0", "v3.01", "65535.0", "v3.0\n" })
                Reject(() => ReleaseAsset.Parse(Json(tag), Current), tag);
            foreach (string malformed in new[] {
                Json().Replace("prerelease\":false", "prerelease\":true"),
                Json().Replace("draft\":false", "draft\":true"),
                Json().Replace("uploaded", "open"), Json().Replace("Setup.exe", "Setup.zip"),
                Json().Replace("github.com", "github.com.invalid"),
                Json().Replace("/releases/download/", "/releases/beta/"),
                Json().Replace("SHIMADAFINANCIER", "other"),
                Json().Replace("https:", "http:"), Json().Replace(Placeholder, "none"),
                Json(size: 0), Json(size: ReleaseAsset.MaxSize + 1)
            }) Reject(() => ReleaseAsset.Parse(malformed, Current), malformed);

            Assert(ReleaseAsset.AllowedRedirect(new Uri(Cdn)), "GitHub assets");
            foreach (string denied in new[] { "http://objects.githubusercontent.com/a",
                "https://objects.githubusercontent.com.evil.invalid/a", "https://bad@release-assets.githubusercontent.com/a",
                "https://github.com/bad", "https://objects.githubusercontent.com:8080/a",
                "https://objects.githubusercontent.com/a#fragment", "file:///C:/path", "/relative" })
                Assert(!ReleaseAsset.AllowedRedirect(new Uri(denied, UriKind.RelativeOrAbsolute)), "unsafe redirect");
        }

        static void CheckHttp(string folder)
        {
            var fake = new FakeGithub();
            using (var client = new HttpClient(fake))
            {
                var token = CancellationToken.None;
                foreach (int status in new[] { 403, 404, 429 })
                {
                    fake.Replies.Enqueue(new HttpResponseMessage((HttpStatusCode)status));
                    Reject(() => ReleaseAsset.Check(client, Current, token).GetAwaiter().GetResult(), "API unavailable");
                }
                fake.Redirect(Cdn);
                Reject(() => ReleaseAsset.Check(client, Current, token).GetAwaiter().GetResult(), "metadata redirect");
                fake.Content(new ByteArrayContent(new byte[512 * 1024 + 1]));
                Reject(() => ReleaseAsset.Check(client, Current, token).GetAwaiter().GetResult(), "oversized metadata");
                fake.Content(new StringContent(Json()));
                var release = ReleaseAsset.Check(client, Current, token).GetAwaiter().GetResult();
                Assert(fake.Urls.TrueForAll(url => url == ReleaseAsset.Latest), "fixed endpoint");
                fake.Redirect("https://other.invalid/setup");
                Reject(() => release.Download(client, folder, null, token).GetAwaiter().GetResult(), "wrong origin");
                fake.Redirect(Cdn);
                fake.Redirect(Cdn);
                fake.Redirect(Cdn);
                Reject(() => release.Download(client, folder, null, token).GetAwaiter().GetResult(), "redirect loop");
                foreach (int size in new[] { 122, 124, 123 })
                {
                    fake.Content(new ByteArrayContent(new byte[size]));
                    Reject(() => release.Download(client, folder, null, token).GetAwaiter().GetResult(), "size or hash");
                }
                Assert(fake.Replies.Count == 0 && Directory.GetFileSystemEntries(folder).Length == 0, "cleanup failures");
                var cancelled = new CancellationToken(true);
                try { release.Download(client, folder, null, cancelled).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { ++tested; return; }
                throw new Exception("Cancellation ignored.");
            }
        }

        static string Digest(string path)
        {
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(path))
                return "sha256:" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }

        static void CheckPackage(string path, string folder)
        {
            var version = AssemblyName.GetAssemblyName(path).Version;
            var tag = "v" + version.ToString(version.Build > 0 ? 3 : 2);
            int size = checked((int)new FileInfo(path).Length);
            var hash = Digest(path);
            var before = new Version("0.0.0.0");
            var release = ReleaseAsset.Parse(Json(tag, size, hash), before);
            release.Verify(path);
            ++tested;
            var mismatch = ReleaseAsset.Parse(Json("v99.55.44", size, hash), before);
            Reject(() => mismatch.Verify(path), "version mismatch");
            var self = Assembly.GetExecutingAssembly().Location;
            var wrong = ReleaseAsset.Parse(Json(tag, checked((int)new FileInfo(self).Length), Digest(self)), before);
            Reject(() => wrong.Verify(self), "wrong assembly");
            var fake = new FakeGithub();
            fake.Redirect(Cdn);
            fake.Content(new StreamContent(File.OpenRead(path)));
            using (var client = new HttpClient(fake))
            {
                string saved = release.Download(client, folder, null, CancellationToken.None).GetAwaiter().GetResult();
                try
                {
                    Assert(fake.Urls.Count == 2 && fake.Urls[0] == release.Url && fake.Urls[1] == Cdn, "download path");
                    Assert(Digest(saved) == hash && Path.GetFileName(saved) == "Setup.exe", "verified saved package");
                }
                finally
                {
                    File.Delete(saved);
                    Directory.Delete(Path.GetDirectoryName(saved), false);
                }
            }
        }

        static int Main(string[] args)
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                CheckMetadata();
                CheckHttp(root);
                if (args.Length > 0) CheckPackage(Path.GetFullPath(args[0]), root);
                Console.WriteLine("PASS {0} offline release checks{1}", tested, args.Length > 0 ? ", including Windows attachment policy" : "");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally { Directory.Delete(root, false); }
        }
    }
}
