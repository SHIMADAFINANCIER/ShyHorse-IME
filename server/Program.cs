using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using MongoDB.Driver;
using ShyHorse.Cloud;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var token = config["AdminToken"] ?? "";
if (token.Length < 32 || token.Length > 256 || token.Any(c => c is < '!' or > '~'))
    throw new InvalidOperationException("请将 AdminToken 设置为 32～256 位随机密钥。");
var adminHeader = Encoding.ASCII.GetBytes("Bearer " + token);
var trustProxy = config.GetValue("TrustProxy", false);
int uploads = config.GetValue("UploadsPerMinute", 10);
if (uploads is < 1 or > 1000) throw new InvalidOperationException("UploadsPerMinute 须为 1～1000。");
int imports = config.GetValue("ImportsPerMinute", 30);
if (imports is < 1 or > 1000) throw new InvalidOperationException("ImportsPerMinute 须为 1～1000。");

builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = DictionaryDocument.MaxBytes;
    o.Limits.MaxRequestBufferSize = 64 * 1024;
    o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
});
// Neither search terms nor request data belong in logs.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("MongoDB", LogLevel.Warning);
builder.Services.AddRateLimiter(options =>
{
    // Keep capacity for reads, moderation and health checks while parsing large uploads.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        string pool = !HttpMethods.IsPost(ctx.Request.Method) ? "read"
            : ctx.Request.Path.StartsWithSegments("/api/v1/entries/imports") ? "imports" : "upload";
        return RateLimitPartition.GetConcurrencyLimiter(pool, key => new ConcurrencyLimiterOptions
        {
            PermitLimit = key == "upload" ? 2 : key == "imports" ? 16 : 32,
            QueueLimit = key == "upload" ? 6 : 0,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    });
    options.AddPolicy("read", ctx => Limit(ctx, 120));
    options.AddPolicy("upload", ctx => Limit(ctx, uploads));
    options.AddPolicy("imports", ctx => Limit(ctx, imports));
    options.OnRejected = async (rejected, ct) =>
    {
        var response = rejected.HttpContext.Response;
        response.StatusCode = 429;
        response.Headers.RetryAfter = "60";
        await response.WriteAsJsonAsync(new { message = "操作频繁，请稍后再试。" }, ct);
    };
});

var app = builder.Build();
using var client = OpenMongo(config["Mongo:Uri"]);
var store = new EntryStore(client.GetDatabase(config["Mongo:Database"] ?? "shyhorse"));
try
{
    using var initialization = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    await store.InitializeAsync(initialization.Token);
}
catch (Exception ex)
{
    // Mongo driver diagnostics can contain connection details. Never print the URI.
    app.Logger.LogCritical("MongoDB 初始化失败（{Type}），请检查服务状态、连接和数据库权限。", ex.GetType().Name);
    Environment.ExitCode = 1;
    return;
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    try { await next(ctx); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex) when (!ctx.Response.HasStarted)
    {
        IResult result;
        if (ex is InvalidDataException invalid)
            result = Results.BadRequest(new { message = invalid.Message });
        else if (ex is BadHttpRequestException bad)
            result = Error(bad.StatusCode, bad.StatusCode == 413 ? "词库超过 2 MB，请拆分上传。" : "请求格式错误。");
        else
        {
            app.Logger.LogError("云端词库请求失败（{Type}）。", ex.GetType().Name);
            result = Error(503, "词条广场暂时不可用，请稍后再试。");
        }
        await result.ExecuteAsync(ctx);
    }
});
app.UseRouting();
app.UseRateLimiter();

app.MapGet("/healthz", async (CancellationToken ct) =>
{
    using var check = CancellationTokenSource.CreateLinkedTokenSource(ct);
    check.CancelAfter(TimeSpan.FromSeconds(3));
    await store.PingAsync(check.Token);
    return Results.Ok(new { status = "ok" });
});

var api = app.MapGroup("/api/v1/entries");
api.MapGet("", (HttpRequest request, CancellationToken ct) => store.ListAsync(request, false, ct))
    .RequireRateLimiting("read");
api.MapPost("", async (HttpRequest request, CancellationToken ct) =>
{
    if (!request.HasJsonContentType()) return Error(415, "请使用 UTF-8 编码的 JSON。");
    if (request.ContentLength > DictionaryDocument.MaxBytes) return Error(413, "词库超过 2 MB，请拆分上传。");
    var entries = await DictionaryDocument.ReadEntriesAsync(request.Body, ct);
    return await store.AddAsync(entries, ct);
}).RequireRateLimiting("upload");
api.MapPost("/imports", async (HttpRequest request, CancellationToken ct) =>
{
    if (!request.HasJsonContentType()) return Error(415, "请使用 UTF-8 编码的 JSON。");
    if (request.ContentLength > DictionaryDocument.MaxImportBytes) return Error(413, "导入事件超过 4 KB。");
    var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = DictionaryDocument.MaxImportBytes;
    var report = await DictionaryDocument.ReadImportAsync(request.Body, ct);
    return await store.CountAsync(report, ct);
}).RequireRateLimiting("imports");

// Management is only for docker compose exec on the API container's loopback.
// Never turn a forwarded address into an authorization decision.
var admin = app.MapGroup("/admin/entries").AddEndpointFilter(async (context, next) =>
{
    var ctx = context.HttpContext;
    var headers = ctx.Request.Headers;
    if (ctx.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
        headers.Keys.Any(k => k.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)) ||
        headers.ContainsKey("Forwarded") || headers.ContainsKey("X-Real-IP") ||
        !CryptographicOperations.FixedTimeEquals(adminHeader, Encoding.UTF8.GetBytes(headers.Authorization.ToString())))
        return Error(401, "需要本地管理员授权。");
    return await next(context);
});
admin.MapGet("", (HttpRequest request, CancellationToken ct) => store.ListAsync(request, true, ct));
admin.MapGet("/{id}", (string id, CancellationToken ct) => store.GetAsync(id, ct));
admin.MapDelete("/{id}", (string id, CancellationToken ct) => store.DeleteAsync(id, ct));

var recovery = RecoverAsync(app.Lifetime.ApplicationStopping);
await app.RunAsync();
await recovery;

async Task RecoverAsync(CancellationToken ct)
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
    try
    {
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await store.RepairAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                app.Logger.LogWarning("导入次数同步将在下一轮重试（{Type}）。", ex.GetType().Name);
            }
        }
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
}

static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);

RateLimitPartition<string> Limit(HttpContext ctx, int permits)
{
    // TrustProxy is enabled only on an isolated network behind one Caddy hop.
    // Use the rightmost hop for throttling only. Leave Connection.RemoteIpAddress intact.
    var ip = ctx.Connection.RemoteIpAddress;
    if (trustProxy && ctx.Request.Headers.TryGetValue("X-Forwarded-For", out var chain))
    {
        var last = chain.ToString();
        if (IPAddress.TryParse(last[(last.LastIndexOf(',') + 1)..].Trim(), out var source))
            ip = source;
    }
    if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
    return RateLimitPartition.GetFixedWindowLimiter(ip?.ToString() ?? "unknown", _ =>
        new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
}

static MongoClient OpenMongo(string? uri)
{
    try
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        var settings = MongoClientSettings.FromConnectionString(uri);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(8);
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);
        settings.SocketTimeout = TimeSpan.FromSeconds(12);
        settings.MaxConnectionPoolSize = 32;
        return new MongoClient(settings);
    }
    catch (Exception)
    {
        throw new InvalidOperationException("请设置有效的 Mongo__Uri。");
    }
}
