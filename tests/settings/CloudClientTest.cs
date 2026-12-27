using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // No arguments: offline. An explicit loopback URL exercises the live API
    // against its disposable test database, without opening a local profile.
    internal static class CloudClientTest
    {
        const string Id = "aabbccddeeff001122334455";
        const string Other = "0123456789abcdef01234567";
        const string Url = "https://cloud.invalid";
        const string Path = "/api/v1/entries";
        const string Name = "我的私密词库";
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        static readonly string Event = Guid.NewGuid().ToString("N");
        static readonly string Marker = Guid.NewGuid().ToString("N").Substring(0, 12);
        static readonly object[] Grid = {
            new object[] { "你", "你", 0, 0 }, new object[] { "家", "+", 1, 1 },
            new object[] { "里人", "里人", 2, 2 }, new object[] { "身体健康", "身体健康", 4, 4 },
            new object[] { null, "", null, null }
        };
        static readonly object[] Rows = {
            new { group = 7, word = "你家里人身体健康" + Marker, py = "nijialirenshentijiankang", @protected = false,
                privateField = "secret", items = new object[] {
                    new { text = "你+里人身体健康" + Marker, cuts = new[] {1,2,4}, enabled = true, grid = Grid, privateField = "secret" },
                    new { text = "身体健康 " + Marker, cuts = new[] {2}, enabled = false, grid = (object)null }
                } },
            new { group = 7, word = "操作" + Marker, py = "caozuo", @protected = true, items = new object[0] }
        };
        static readonly string Profile = Json.Serialize(new {
            version = 1, groups = new[] { new { id = 7, name = Name }, new { id = 8, name = "另一词库" } },
            records = Rows.Concat(new object[] {
                new { group = 8, word = "本地词条", py = "", @protected = false, items = new object[0] }
            }), quick = "secret", general = "secret", keys = "secret"
        });
        static readonly string All = Json.Serialize(new { name = Name, records = Rows });
        static readonly string One = Json.Serialize(new { name = Name, records = Rows.Take(1) });

        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Square: " + reason);
        }

        sealed class Stub : HttpMessageHandler
        {
            internal string body, address, result, beforeRetry, mime = "application/json";
            internal int calls;
            internal bool failOnce;
            internal HttpStatusCode status = HttpStatusCode.OK;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                ++calls;
                address = request.RequestUri.AbsoluteUri;
                Check(request.Headers.Authorization == null && !request.Headers.Contains("Cookie"), "credentials");
                body = request.Content == null ? null : await request.Content.ReadAsStringAsync();
                Check((body == null && request.Method == HttpMethod.Get) ||
                    (body != null && request.Method == HttpMethod.Post), "method");
                if (failOnce)
                {
                    failOnce = false;
                    beforeRetry = body;
                    throw new HttpRequestException("test: lost acknowledgement");
                }
                return new HttpResponseMessage(status) {
                    Content = new StringContent(result ?? "{}", ProfileCodec.Utf8, mime)
                };
            }
        }

        static Fields List(CloudClient api, string query = null, string sort = null, int page = 1)
        {
            return api.ListAsync(page, query, sort, CancellationToken.None).GetAwaiter().GetResult();
        }

        static Fields Upload(CloudClient api, string selection, string word = null, int group = 7)
        {
            return api.UploadAsync(Profile, group, word, selection, CancellationToken.None).GetAwaiter().GetResult();
        }

        static int Count(CloudClient api, string[] ids, string key = null)
        {
            return api.CountAsync(key ?? Event, ids, CancellationToken.None).GetAwaiter().GetResult();
        }

        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Square: invalid input accepted");
        }

        static void Offline()
        {
            var stub = new Stub();
            using (var http = new HttpClient(stub))
            {
                var api = new CloudClient(Url, http);
                foreach (var bad in new[] { "", "http://cloud.invalid", "https://u:p@cloud.invalid",
                    Url + "/other", Url + "?x=1", Url + "#frag", "file:///x" })
                    Reject(() => List(new CloudClient(bad, http)));
                Reject(() => Upload(api, All, group: 0));
                Reject(() => Upload(api, null));
                Reject(() => Upload(api, One));
                Reject(() => Upload(api, All, "操作" + Marker));
                Reject(() => Upload(api, All.Replace("caozuo", "cao")));
                Reject(() => Upload(api, All.Replace(Name, "已改名")));
                Reject(() => List(api, new string('a', 65)));
                Reject(() => List(api, sort: "hot&sort=new"));
                Reject(() => List(api, page: 0));
                Reject(() => Count(api, new string[0]));
                Reject(() => Count(api, Enumerable.Range(1, 11).Select(n => n.ToString("x24")).ToArray()));
                Reject(() => Count(api, new[] { Id, Id }));
                Reject(() => Count(api, new[] { Id.ToUpperInvariant() }));
                Reject(() => Count(api, new[] { Id }, "unsafe"));
                Check(stub.calls == 0, "invalid requests reached the network");

                stub.result = "{\"added\":1,\"duplicates\":1}";
                Upload(api, One, "你家里人身体健康" + Marker);
                Check(stub.body.Contains("你家") && !stub.body.Contains("操作") && !stub.body.Contains("本地词条") &&
                    ((object[])((Fields)Json.DeserializeObject(stub.body))["records"]).Length == 1, "single word scope");
                Reject(() => Upload(api, All)); // response describes only two of the three schemes
                stub.result = "{\"added\":3,\"duplicates\":0}";
                Upload(api, All);
                string document = stub.body;
                Check(stub.address == Url + Path && document.Contains("\"group\":1") && document.Contains("词条广场") &&
                    !document.Contains(Name) && !document.Contains("另一词库") && !document.Contains("本地词条") &&
                    !document.Contains("secret") && !document.Contains("quick") && !document.Contains("keys") &&
                    !document.Contains("general") && document.Contains(Json.Serialize(Grid)), "privacy and grid");
                stub.result = "{\"added\":4,\"duplicates\":-1}";
                Reject(() => Upload(api, All));

                var choice = new { text = "你+里人身体健康", cuts = new[] {1,2,4}, enabled = true, grid = Grid };
                var entry = new { id = Id, word = "你家里人身体健康", py = "ni", @protected = false,
                    items = new[] { choice }, imports = 3000000000L, createdAt = "2026-01-01T01:02:03.45Z" };
                string valid = Json.Serialize(new { items = new[] { entry }, page = 1, hasMore = false });
                stub.result = valid;
                var rows = (object[])List(api, "a&b +")["items"];
                Check(rows.Length == 1 && (long)((Fields)rows[0])["imports"] == 3000000000L, "64-bit count");
                Check(stub.address == Url + Path + "?page=1&sort=hot&q=a%26b%20%2B" && stub.body == null, "query encoding");
                List(api, sort: "new");
                Check(stub.address == Url + Path + "?page=1&sort=new&q=", "latest");
                foreach (string invalid in new[] { "not-json", "{}", valid.Replace("[1,2,4]", "[4,2,1]"),
                    valid.Replace("\"grid\":", "\"hidden\":"), valid.Replace("\"py\":\"ni\"", "\"py\":\"NI\""),
                    valid.Replace("\"enabled\":true", "\"enabled\":true,\"other\":1"), valid.Replace(".45Z", ""),
                    valid.Replace(Id, Id.ToUpperInvariant()), valid.Replace("3000000000", "-1"),
                    valid.Replace("3000000000", "0.5"), valid.Replace("\"page\":1", "\"page\":2"),
                    valid.Replace("\"word\":", "\"group\":1,\"word\":"),
                    valid.Replace(Json.Serialize(choice), Json.Serialize(choice) + "," + Json.Serialize(choice)),
                    valid.Replace(Json.Serialize(entry), Json.Serialize(entry) + "," + Json.Serialize(entry)) })
                {
                    stub.result = invalid;
                    Reject(() => List(api));
                }
                stub.result = valid;
                stub.mime = "text/html";
                Reject(() => List(api));
                stub.mime = "application/json";
                stub.status = HttpStatusCode.TemporaryRedirect;
                Reject(() => List(api));

                stub.status = HttpStatusCode.OK;
                stub.result = "{\"counted\":0}";
                stub.failOnce = true;
                var ids = new[] { Id, Other };
                int before = stub.calls;
                Check(Count(api, ids) == 0 && stub.calls == before + 2, "retry idempotent acknowledgement");
                Check(stub.body == stub.beforeRetry && stub.body == Json.Serialize(new { eventId = Event, ids }) &&
                    stub.address == Url + Path + "/imports", "retry body privacy and event stability");
                stub.result = "{\"counted\":3}";
                Reject(() => Count(api, ids));
                before = stub.calls;
                stub.status = (HttpStatusCode)429;
                Reject(() => Count(api, ids));
                Check(stub.calls == before + 1, "respect rate limits");
            }
            Console.WriteLine("PASS square scope, privacy, integrity, strict list validation and idempotent count retry");
        }

        static void RoundTrip(CloudClient api)
        {
            var created = Upload(api, All);
            Check((int)created["added"] == 3 && (int)Upload(api, All)["duplicates"] == 3, "scheme counts");
            var entries = ((object[])List(api, Marker, "new")["items"]).Cast<Fields>().ToArray();
            Check(entries.Length == 3 && entries.Count(e => (bool)e["protected"]) == 1 &&
                entries.All(e => e.Count == 7 && !e.ContainsKey("group")), "flat entries");
            var choices = entries.SelectMany(e => (object[])e["items"]).Cast<Fields>().ToArray();
            var split = choices.Single(i => (bool)i["enabled"]);
            var disabled = choices.Single(i => !(bool)i["enabled"]);
            Check(Json.Serialize(split["grid"]) == Json.Serialize(Grid) && Json.Serialize(split["cuts"]) == "[1,2,4]" &&
                Json.Serialize(disabled["cuts"]) == "[2]" && (string)disabled["text"] == "身体健康 " + Marker,
                "grid, cuts and spaces");
            var plan = DictionaryTransfer.SquarePreview(ProfileCodec.Initial(false), entries, 1, null);
            Check(plan.records.Length == 2 && plan.ids.Length == 3, "local merge");
            string[] ids = plan.ids.Take(2).ToArray();
            Check(Count(api, ids) == 2 && Count(api, ids.Reverse().ToArray()) == 0, "idempotent counts");
            var hot = ((object[])List(api, Marker)["items"]).Cast<Fields>().ToArray();
            Check(hot.Length == 3 && Convert.ToInt64(hot[2]["imports"]) == 0 &&
                hot.Take(2).All(e => ids.Contains((string)e["id"]) && Convert.ToInt64(e["imports"]) == 1), "popular");
            Console.WriteLine("PASS desktop square client with local API");
        }

        public static void Main(string[] args)
        {
            Offline();
            if (args.Length == 0) return;
            Check(args.Length == 1 && args[0].StartsWith("http://127.0.0.1:", StringComparison.Ordinal), "test URL");
            RoundTrip(new CloudClient(args[0]));
        }
    }
}
