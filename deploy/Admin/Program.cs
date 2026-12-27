using System.Net.Http.Headers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

// Invoked by the container health check or through docker compose exec.
// No caller-supplied URL, system proxy or redirect can receive the admin token.
var action = args.ElementAtOrDefault(0);
var value = args.ElementAtOrDefault(1) ?? "";
var request = new HttpRequestMessage();
string path;
switch (action)
{
    case "health":
        path = "/healthz";
        break;
    case "list":
        if (value.Length == 0) value = "1";
        if (!Regex.IsMatch(value, @"\A(?:[1-9][0-9]{0,3}|10000)\z")) return 2;
        var query = args.ElementAtOrDefault(2) ?? "";
        if (query.Length > 64 || query.Any(char.IsControl)) return 2;
        path = $"/admin/entries?sort=new&page={value}&q={Uri.EscapeDataString(query)}";
        break;
    case "show":
    case "delete":
        if (!Regex.IsMatch(value, @"\A[a-f0-9]{24}\z")) return 2;
        path = "/admin/entries/" + value;
        if (action == "delete") request.Method = HttpMethod.Delete;
        break;
    default:
        return 2;
}
if (action != "health")
{
    var token = Environment.GetEnvironmentVariable("AdminToken");
    if (string.IsNullOrEmpty(token)) return 2;
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
}
request.RequestUri = new Uri("http://127.0.0.1:8080" + path);
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
{
    Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 8 * 1024 * 1024
};
try
{
    using var result = await http.SendAsync(request);
    if (!result.IsSuccessStatusCode)
    {
        Console.Error.WriteLine($"请求失败，HTTP {(int)result.StatusCode}。");
        return 1;
    }
    if (action == "health") return 0;
    var text = await result.Content.ReadAsStringAsync();
    if (text.Length == 0) Console.WriteLine("操作成功。");
    else
    {
        using var json = JsonDocument.Parse(text);
        Console.WriteLine(JsonSerializer.Serialize(json.RootElement, new JsonSerializerOptions {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }
    return 0;
}
catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
{
    Console.Error.WriteLine("未获得有效响应，请检查 API 与数据库。");
    return 1;
}
