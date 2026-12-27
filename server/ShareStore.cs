using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace ShyHorse.Cloud;

internal sealed class SquareEntry
{
    public ObjectId Id { get; set; } = ObjectId.GenerateNewId();
    public DateTime CreatedAt { get; set; }
    public long Imports { get; set; }
    public required string Digest { get; set; }
    public required string Search { get; set; }
    public required string Document { get; set; }

    internal object Public()
    {
        var plan = DictionaryDocument.ParsePlan(Document);
        return new { id = Id.ToString(), plan.Word, plan.Py, plan.Protected, plan.Items, Imports, CreatedAt };
    }
}

// Standalone MongoDB has atomic writes per document. Keep each import receipt
// immutable except for its completion flag. A client retry cannot add a vote.
internal sealed class ImportEvent
{
    public required string Id { get; set; }
    public required ObjectId[] Request { get; set; }
    public required ObjectId[] Ids { get; set; }
    public bool Pending { get; set; } = true;
}

internal sealed class EntryStore(IMongoDatabase db)
{
    private readonly IMongoCollection<SquareEntry> entries = db.GetCollection<SquareEntry>("entries");
    private readonly IMongoCollection<ImportEvent> events = db.GetCollection<ImportEvent>("importEvents");
    private const int PageSize = 10;
    private const int LastPage = 10000;
    private static readonly FilterDefinitionBuilder<SquareEntry> Filter = Builders<SquareEntry>.Filter;

    internal async Task InitializeAsync(CancellationToken ct)
    {
        var keys = Builders<SquareEntry>.IndexKeys;
        await entries.Indexes.CreateManyAsync([
            new CreateIndexModel<SquareEntry>(keys.Ascending(s => s.Digest), new CreateIndexOptions { Unique = true }),
            new CreateIndexModel<SquareEntry>(keys.Descending(s => s.CreatedAt).Descending(s => s.Id)),
            new CreateIndexModel<SquareEntry>(keys.Descending(s => s.Imports).Descending(s => s.CreatedAt).Descending(s => s.Id))
        ], ct);
        var eventKeys = Builders<ImportEvent>.IndexKeys;
        await events.Indexes.CreateManyAsync([
            new CreateIndexModel<ImportEvent>(eventKeys.Ascending(e => e.Ids)),
            new CreateIndexModel<ImportEvent>(eventKeys.Ascending(e => e.Pending))
        ], ct);
        await RepairAsync(ct);
    }

    internal Task PingAsync(CancellationToken ct) =>
        db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ct);

    internal async Task<IResult> AddAsync(IEnumerable<SquareEntry> plans, CancellationToken ct)
    {
        // Process bounded unordered chunks even for a dense 2 MiB upload.
        // Retrying after a disconnected write cannot reset previous popularity.
        int added = 0, total = 0;
        foreach (var batch in plans.Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            var writes = batch.Select(row => new UpdateOneModel<SquareEntry>(
                Filter.Eq(s => s.Digest, row.Digest),
                new BsonDocument("$setOnInsert", new BsonDocument
                {
                    { "_id", row.Id }, { nameof(row.CreatedAt), row.CreatedAt }, { nameof(row.Imports), 0L },
                    { nameof(row.Search), row.Search }, { nameof(row.Document), row.Document }
                })) { IsUpsert = true });
            try
            {
                var result = await entries.BulkWriteAsync(writes, new BulkWriteOptions { IsOrdered = false }, ct);
                added += result.Upserts.Count;
            }
            catch (MongoBulkWriteException<SquareEntry> ex) when (ex.WriteConcernError == null &&
                ex.UnprocessedRequests.Count == 0 && ex.WriteErrors.Count > 0 &&
                ex.WriteErrors.All(e => e.Category == ServerErrorCategory.DuplicateKey))
            {
                // Another writer may have won the unique digest between lookup and upsert.
                added += ex.Result.Upserts.Count;
            }
            total += batch.Length;
        }
        return Results.Ok(new { added, duplicates = total - added });
    }

    internal async Task<IResult> ListAsync(HttpRequest request, bool admin, CancellationToken ct)
    {
        string sort = request.Query["sort"].FirstOrDefault() ?? (admin ? "new" : "hot");
        string q = request.Query["q"].ToString();
        if (sort is not ("hot" or "new") || q.Length > 64 || q.Any(char.IsControl) ||
            !int.TryParse(request.Query["page"].FirstOrDefault() ?? "1", out int page) || page is < 1 or > LastPage)
            return Results.BadRequest(new { message = "请按热门或最新排序，搜索最多 64 字，页码须为 1～10000。" });

        var filter = Filter.Empty;
        if (q.Trim().Length != 0)
            filter = Filter.Regex(s => s.Search, new BsonRegularExpression(Regex.Escape(q.Trim().ToLowerInvariant())));
        var order = Builders<SquareEntry>.Sort;
        var rows = await entries.Find(filter, new FindOptions { MaxTime = TimeSpan.FromSeconds(3) })
            .Sort(sort == "hot"
                ? order.Descending(s => s.Imports).Descending(s => s.CreatedAt).Descending(s => s.Id)
                : order.Descending(s => s.CreatedAt).Descending(s => s.Id))
            .Skip((page - 1) * PageSize).Limit(PageSize + 1).ToListAsync(ct);
        return Results.Ok(new { items = rows.Take(PageSize).Select(r => r.Public()), page, hasMore = page < LastPage && rows.Count > PageSize });
    }

    private static IResult Missing() => Results.NotFound(new { message = "未找到该词条方案。" });

    internal async Task<IResult> GetAsync(string id, CancellationToken ct)
    {
        if (!ObjectId.TryParse(id, out var key)) return Missing();
        var row = await entries.Find(s => s.Id == key).FirstOrDefaultAsync(ct);
        return row == null ? Missing() : Results.Ok(row.Public());
    }

    internal async Task<IResult> DeleteAsync(string id, CancellationToken ct)
    {
        if (!ObjectId.TryParse(id, out var key)) return Missing();
        var result = await entries.DeleteOneAsync(s => s.Id == key, ct);
        return result.DeletedCount == 0 ? Missing() : Results.NoContent();
    }

    internal async Task<IResult> CountAsync(DictionaryDocument.Import report, CancellationToken ct)
    {
        var requested = report.Ids.Select(ObjectId.Parse).ToArray();
        var found = await entries.Find(Filter.In(s => s.Id, requested)).Project(s => s.Id).ToListAsync(ct);
        var receipt = new ImportEvent { Id = report.EventId, Request = requested, Ids = found.ToArray() };
        // Avoid storing anonymous events that refer to no valid entry.
        if (found.Count == 0)
            return await ReplayAsync(receipt, ct);
        try
        {
            await events.InsertOneAsync(receipt, cancellationToken: ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await ReplayAsync(receipt, ct);
        }

        await ApplyAsync(receipt, ct);
        return Results.Ok(new { counted = found.Count });
    }

    private async Task<IResult> ReplayAsync(ImportEvent receipt, CancellationToken ct)
    {
        var prior = await events.Find(r => r.Id == receipt.Id).FirstOrDefaultAsync(ct);
        if (prior != null)
        {
            if (!prior.Request.SequenceEqual(receipt.Request))
                return Results.Conflict(new { message = "事件编号已用于其他方案。" });
            if (prior.Pending) await ApplyAsync(prior, ct);
        }
        return Results.Ok(new { counted = 0 });
    }

    private async Task ApplyAsync(ImportEvent receipt, CancellationToken ct)
    {
        // The unique receipt is the source of truth. Derive at most ten counts
        // from its multikey index. $max prevents a slower concurrent refresh
        // from reverting a newer total. Deleted IDs are never resurrected.
        var updates = new List<WriteModel<SquareEntry>>(receipt.Ids.Length);
        foreach (var id in receipt.Ids)
        {
            long count = await events.CountDocumentsAsync(Builders<ImportEvent>.Filter.AnyEq(e => e.Ids, id),
                cancellationToken: ct);
            updates.Add(new UpdateOneModel<SquareEntry>(Filter.Eq(s => s.Id, id),
                Builders<SquareEntry>.Update.Max(s => s.Imports, count)));
        }
        await entries.BulkWriteAsync(updates, new BulkWriteOptions { IsOrdered = false }, ct);
        await events.UpdateOneAsync(e => e.Id == receipt.Id, Builders<ImportEvent>.Update.Set(e => e.Pending, false),
            cancellationToken: ct);
    }

    internal async Task RepairAsync(CancellationToken ct)
    {
        // A disconnect or restart between receipt and refresh leaves a retryable receipt.
        var stale = await events.Find(e => e.Pending).Limit(100).ToListAsync(ct);
        foreach (var receipt in stale) await ApplyAsync(receipt, ct);
    }
}
