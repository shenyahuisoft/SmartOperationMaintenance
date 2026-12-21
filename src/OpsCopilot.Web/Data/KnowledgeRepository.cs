using Dapper;
using OpsCopilot.Web.Models;

namespace OpsCopilot.Web.Data;

public class KnowledgeRepository(SqliteConnectionFactory connectionFactory)
{
    public async Task<List<KnowledgeItem>> GetAllAsync(string? category = null, string sortBy = "updated")
    {
        using var conn = connectionFactory.CreateConnection();
        var orderClause = sortBy switch
        {
            "frequent" => "use_count DESC, updated_at DESC",
            "created" => "created_at DESC",
            _ => "updated_at DESC"
        };

        var sql = string.IsNullOrWhiteSpace(category) || category == "全部"
            ? $"SELECT * FROM knowledge_items ORDER BY {orderClause};"
            : $"SELECT * FROM knowledge_items WHERE category = @Category ORDER BY {orderClause};";

        var items = (await conn.QueryAsync<KnowledgeItem>(sql, new { Category = category })).ToList();
        await HydrateImagesAsync(conn, items);
        return items;
    }

    public async Task<KnowledgeItem?> GetByIdAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        var item = await conn.QueryFirstOrDefaultAsync<KnowledgeItem>(
            "SELECT * FROM knowledge_items WHERE id = @Id;",
            new { Id = id });
        if (item is not null)
        {
            await HydrateImagesAsync(conn, [item]);
        }
        return item;
    }

    public async Task<long> CreateAsync(KnowledgeUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        const string sql = """
            INSERT INTO knowledge_items
                (title, category, keywords, root_cause_notes, standard_reply, source_raw_text, use_count, created_at, updated_at)
            VALUES
                (@Title, @Category, @Keywords, @RootCauseNotes, @StandardReply, @SourceRawText, 0, @Now, @Now);
            SELECT last_insert_rowid();
            """;

        var id = await conn.ExecuteScalarAsync<long>(sql, new
        {
            Title = req.Title.Trim(),
            Category = string.IsNullOrWhiteSpace(req.Category) ? "通用问题" : req.Category.Trim(),
            Keywords = req.Keywords.Trim(),
            RootCauseNotes = req.RootCauseNotes.Trim(),
            StandardReply = req.StandardReply.Trim(),
            SourceRawText = req.SourceRawText.Trim(),
            Now = now
        });

        await ReplaceImagesAsync(conn, id, req.Images, now);
        return id;
    }

    public async Task<bool> UpdateAsync(long id, KnowledgeUpsertRequest req)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        const string sql = """
            UPDATE knowledge_items
            SET title = @Title,
                category = @Category,
                keywords = @Keywords,
                root_cause_notes = @RootCauseNotes,
                standard_reply = @StandardReply,
                source_raw_text = CASE WHEN @SourceRawText = '' THEN source_raw_text ELSE @SourceRawText END,
                updated_at = @Now
            WHERE id = @Id;
            """;

        var affected = await conn.ExecuteAsync(sql, new
        {
            Id = id,
            Title = req.Title.Trim(),
            Category = string.IsNullOrWhiteSpace(req.Category) ? "通用问题" : req.Category.Trim(),
            Keywords = req.Keywords.Trim(),
            RootCauseNotes = req.RootCauseNotes.Trim(),
            StandardReply = req.StandardReply.Trim(),
            SourceRawText = req.SourceRawText.Trim(),
            Now = now
        });

        if (affected > 0)
        {
            await ReplaceImagesAsync(conn, id, req.Images, now);
        }
        return affected > 0;
    }

    public async Task<bool> DeleteAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        await conn.ExecuteAsync("DELETE FROM knowledge_images WHERE knowledge_id = @Id;", new { Id = id });
        var affected = await conn.ExecuteAsync("DELETE FROM knowledge_items WHERE id = @Id;", new { Id = id });
        return affected > 0;
    }

    public async Task<int> IncrementUseCountAsync(long id)
    {
        using var conn = connectionFactory.CreateConnection();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        const string sql = """
            UPDATE knowledge_items
            SET use_count = use_count + 1,
                last_used_at = @Now
            WHERE id = @Id;
            SELECT use_count FROM knowledge_items WHERE id = @Id;
            """;
        return await conn.ExecuteScalarAsync<int>(sql, new { Id = id, Now = now });
    }

    public async Task<List<string>> GetDistinctCategoriesAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var list = await conn.QueryAsync<string>(
            "SELECT DISTINCT category FROM knowledge_items ORDER BY category;");
        return list.ToList();
    }

    public async Task<DashboardStatsDto> GetStatsAsync()
    {
        using var conn = connectionFactory.CreateConnection();
        var totalItems = await conn.ExecuteScalarAsync<int>("SELECT COUNT(1) FROM knowledge_items;");
        var totalUses = await conn.ExecuteScalarAsync<int>("SELECT COALESCE(SUM(use_count), 0) FROM knowledge_items;");

        var categories = (await conn.QueryAsync<CategoryStatDto>("""
            SELECT category AS Category,
                   COUNT(1) AS Count,
                   COALESCE(SUM(use_count), 0) AS TotalUses
            FROM knowledge_items
            GROUP BY category
            ORDER BY TotalUses DESC, Count DESC;
            """)).ToList();

        var topFrequent = (await conn.QueryAsync<KnowledgeItem>("""
            SELECT * FROM knowledge_items
            ORDER BY use_count DESC, updated_at DESC
            LIMIT 10;
            """)).ToList();

        return new DashboardStatsDto
        {
            TotalItems = totalItems,
            TotalUses = totalUses,
            CategoryCount = categories.Count,
            Categories = categories,
            TopFrequentItems = topFrequent
        };
    }

    public async Task<int> BulkImportAsync(IEnumerable<KnowledgeUpsertRequest> items)
    {
        using var conn = connectionFactory.CreateConnection();
        using var tx = conn.BeginTransaction();
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var inserted = 0;

        const string sql = """
            INSERT INTO knowledge_items
                (title, category, keywords, root_cause_notes, standard_reply, source_raw_text, use_count, created_at, updated_at)
            VALUES
                (@Title, @Category, @Keywords, @RootCauseNotes, @StandardReply, @SourceRawText, 0, @Now, @Now);
            """;

        foreach (var req in items)
        {
            if (string.IsNullOrWhiteSpace(req.Title) && string.IsNullOrWhiteSpace(req.StandardReply))
                continue;

            await conn.ExecuteAsync(sql, new
            {
                Title = req.Title.Trim(),
                Category = string.IsNullOrWhiteSpace(req.Category) ? "通用问题" : req.Category.Trim(),
                Keywords = req.Keywords.Trim(),
                RootCauseNotes = req.RootCauseNotes.Trim(),
                StandardReply = req.StandardReply.Trim(),
                SourceRawText = req.SourceRawText.Trim(),
                Now = now
            }, tx);
            inserted++;
        }

        tx.Commit();
        return inserted;
    }

    private static async Task HydrateImagesAsync(System.Data.IDbConnection conn, List<KnowledgeItem> items)
    {
        if (items.Count == 0) return;
        var ids = items.Select(i => i.Id).ToArray();
        var imgs = (await conn.QueryAsync<KnowledgeImageDto>(
            "SELECT id, knowledge_id, file_name, caption, sort_order FROM knowledge_images WHERE knowledge_id IN @Ids ORDER BY sort_order ASC, id ASC;",
            new { Ids = ids })).ToList();

        var lookup = imgs.GroupBy(x => x.KnowledgeId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var item in items)
        {
            if (lookup.TryGetValue(item.Id, out var list))
            {
                item.Images = list;
            }
        }
    }

    private static async Task ReplaceImagesAsync(
        System.Data.IDbConnection conn,
        long knowledgeId,
        List<KnowledgeImageInput>? images,
        string now)
    {
        await conn.ExecuteAsync("DELETE FROM knowledge_images WHERE knowledge_id = @Id;", new { Id = knowledgeId });
        if (images is null || images.Count == 0) return;

        const string insertImgSql = """
            INSERT INTO knowledge_images (knowledge_id, file_name, caption, sort_order, created_at)
            VALUES (@KnowledgeId, @FileName, @Caption, @SortOrder, @Now);
            """;

        int order = 0;
        foreach (var img in images)
        {
            if (string.IsNullOrWhiteSpace(img.FileName)) continue;
            await conn.ExecuteAsync(insertImgSql, new
            {
                KnowledgeId = knowledgeId,
                FileName = Path.GetFileName(img.FileName.Trim()),
                Caption = (img.Caption ?? string.Empty).Trim(),
                SortOrder = order++,
                Now = now
            });
        }
    }
}
