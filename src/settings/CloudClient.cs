using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // The WebView never specifies a host, path, headers or request body.
    internal sealed class CloudClient
    {
        static readonly Lazy<HttpClient> Transport = new Lazy<HttpClient>(() => CreateTransport(20));
        // Large dictionaries may queue briefly on the small cloud host. Keep
        // search and count requests on the normal, shorter timeout.
        static readonly Lazy<HttpClient> UploadTransport = new Lazy<HttpClient>(() => CreateTransport(60));

        static HttpClient CreateTransport(int seconds)
        {
            return new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                SslProtocols = SslProtocols.Tls12, MaxResponseHeadersLength = 16
            }) { Timeout = TimeSpan.FromSeconds(seconds), MaxResponseContentBufferSize = DictionaryTransfer.CloudBytes };
        }

        readonly string baseUrl;
        readonly HttpClient client;
        internal CloudClient(string baseUrl, HttpClient client = null)
        {
            this.baseUrl = (baseUrl ?? "").Trim();
            this.client = client;
        }

        string Endpoint()
        {
            if (baseUrl.Length == 0)
                throw new InvalidDataException("词条广场尚未配置服务地址。仍可使用本地词库和剪贴板导入导出。");
            Uri uri;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) || !uri.IsWellFormedOriginalString() ||
                uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.AbsolutePath != "/" ||
                (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.Host == "127.0.0.1")))
                throw new InvalidDataException("词条广场服务地址无效，请检查 HTTPS 配置。");
            return uri.GetLeftPart(UriPartial.Authority) + "/api/v1/entries";
        }

        static bool ValidId(string value)
        {
            return value != null && Regex.IsMatch(value, @"\A[0-9a-f]{24}\z");
        }

        static InvalidDataException InvalidResponse()
        {
            return new InvalidDataException("词条广场返回的数据格式不正确，请稍后重试。");
        }

        static T Field<T>(Fields row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || !(value is T)) throw InvalidResponse();
            return (T)value;
        }

        static Fields Parse(byte[] bytes, bool list)
        {
            int limit = list ? DictionaryTransfer.CloudBytes : 1024;
            if (bytes.Length > limit) throw InvalidResponse();
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = limit, RecursionLimit = 12 };
                var root = json.DeserializeObject(ProfileCodec.Utf8.GetString(bytes)) as Fields;
                if (root == null) throw InvalidResponse();
                return root;
            }
            catch (ArgumentException) { throw InvalidResponse(); }
            catch (InvalidOperationException) { throw InvalidResponse(); }
            catch (FormatException) { throw InvalidResponse(); }
            catch (OverflowException) { throw InvalidResponse(); }
        }

        internal async Task<Fields> ListAsync(int page, string query, string sort, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            query = (query ?? "").Trim();
            if (String.IsNullOrEmpty(sort)) sort = "hot";
            if ((sort != "hot" && sort != "new") || page < 1 || page > 10000 ||
                query.Length > 64 || query.Any(Char.IsControl))
                throw new InvalidDataException("请检查排序、页码和搜索内容，关键词不要超过 64 个字。");
            string url = Endpoint() + "?page=" + page.ToString(CultureInfo.InvariantCulture) + "&sort=" + sort;
            try { url += "&q=" + Uri.EscapeDataString(query); }
            catch (UriFormatException) { throw new InvalidDataException("搜索内容有误，请重新输入。"); }
            var root = await SendAsync(url, null, token).ConfigureAwait(false);
            var items = Field<object[]>(root, "items");
            if (root.Count != 3 || items.Length > 10 || Field<int>(root, "page") != page) throw InvalidResponse();
            Field<bool>(root, "hasMore");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (object item in items)
            {
                var row = item as Fields;
                string id = Field<string>(row, "id"), date = Field<string>(row, "createdAt");
                object imports = Field<object>(row, "imports");
                DateTimeOffset parsed;
                if (row.Count != 7 || !ValidId(id) || !ids.Add(id) ||
                    (!(imports is int || imports is long) || Convert.ToInt64(imports) < 0) ||
                    !DateTimeOffset.TryParseExact(date, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed))
                    throw InvalidResponse();
                DictionaryTransfer.ValidateSquareEntry(row);
            }
            return root;
        }

        internal async Task<Fields> UploadAsync(string profileJson, int? groupId, string word,
            string selectionJson, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string url = Endpoint(), document;
            int total = 0;
            try
            {
                document = await Task.Run(() => DictionaryTransfer.CloudExport(profileJson, groupId, word,
                    selectionJson, out total), token).ConfigureAwait(false);
            }
            catch (ArgumentException) { throw new InvalidDataException("所选内容格式有误，请重新选择。"); }
            catch (InvalidOperationException) { throw new InvalidDataException("请检查词库内容或分开上传。"); }
            var result = await SendAsync(url, document, token, upload: true).ConfigureAwait(false);
            int added = Field<int>(result, "added"), duplicates = Field<int>(result, "duplicates");
            if (result.Count != 2 || added < 0 || duplicates < 0 || (long)added + duplicates != total)
                throw InvalidResponse();
            return result;
        }

        // Called only after a successful local save. Send the new entry IDs
        // and one random event identifier; never transmit destination metadata.
        internal async Task<int> CountAsync(string eventId, string[] ids, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (eventId == null || !Regex.IsMatch(eventId, @"\A[0-9a-f]{32}\z") ||
                ids == null || ids.Length < 1 || ids.Length > 10)
                throw new InvalidDataException("导入计数请求无效。");
            var snapshot = (string[])ids.Clone();
            if (!snapshot.All(ValidId) || snapshot.Distinct(StringComparer.Ordinal).Count() != snapshot.Length)
                throw new InvalidDataException("导入计数含无效或重复的词条。");
            var body = new JavaScriptSerializer().Serialize(new { eventId, ids = snapshot });
            var result = await SendAsync(Endpoint() + "/imports", body, token, true).ConfigureAwait(false);
            int count = Field<int>(result, "counted");
            if (result.Count != 1 || count < 0 || count > snapshot.Length) throw InvalidResponse();
            return count;
        }

        static InvalidDataException ServiceError(int code)
        {
            switch (code)
            {
                case 400: case 422: return new InvalidDataException("请求未通过校验，请检查所选词条或搜索内容。");
                case 409: return new InvalidDataException("导入计数与上次请求不一致。");
                case 413: return new InvalidDataException("词库过大，请分开上传。");
                case 429: return new InvalidDataException("请求过多，请稍后再试。");
                default: return new InvalidDataException("词条广场暂时不可用，请稍后重试。");
            }
        }

        // An acknowledgement can be lost after the server records an import.
        // Retry once with the identical event and IDs; don't retry user uploads.
        async Task<Fields> SendAsync(string url, string body, CancellationToken token, bool retry = false, bool upload = false)
        {
            var http = client ?? (upload ? UploadTransport : Transport).Value;
            for (;;)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using (var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url))
                    {
                        if (body != null) request.Content = new StringContent(body, ProfileCodec.Utf8, "application/json");
                        using (var response = await http.SendAsync(request,
                            HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                        {
                            token.ThrowIfCancellationRequested();
                            int code = (int)response.StatusCode;
                            if (code == 200)
                            {
                                var content = response.Content;
                                if (content == null || content.Headers.ContentType == null ||
                                    !String.Equals(content.Headers.ContentType.MediaType, "application/json",
                                        StringComparison.OrdinalIgnoreCase)) throw InvalidResponse();
                                var bytes = await content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                return Parse(bytes, body == null);
                            }
                            if (!retry || (code != 408 && code < 500)) throw ServiceError(code);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (!retry) throw new InvalidDataException("连接词条广场超时，请稍后重试。");
                }
                catch (HttpRequestException)
                {
                    token.ThrowIfCancellationRequested();
                    if (!retry) throw new InvalidDataException("无法连接词条广场，请检查网络或稍后重试。");
                }
                retry = false;
                await Task.Delay(500, token).ConfigureAwait(false);
            }
        }
    }
}
