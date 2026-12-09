using System.Globalization;
using Microsoft.Data.Sqlite;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Data.Repositories;

public sealed class QuestionBankRepository : IQuestionBankRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public QuestionBankRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<int> GetQuestionCountAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Questions;";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<List<Stimulus>> GetAllStimuliAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Type, Title, ContentArabic, MediaPath, PreReadSeconds FROM Stimuli ORDER BY Id;";

        var list = new List<Stimulus>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadStimulus(reader));
        }
        return list;
    }

    public async Task<List<Question>> GetAllQuestionsAsync(
        string? domain = null,
        string? subSkill = null,
        string? searchText = null,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);

        var stimuliMap = await LoadStimuliMapAsync(conn, ct);
        var optionsMap = await LoadOptionsMapAsync(conn, ct);

        await using var cmd = conn.CreateCommand();
        var conditions = new List<string>();

        if (!string.IsNullOrWhiteSpace(domain) && domain != "الكل")
        {
            conditions.Add("Domain = $domain");
            cmd.Parameters.AddWithValue("$domain", domain);
        }

        if (!string.IsNullOrWhiteSpace(subSkill) && subSkill != "الكل")
        {
            conditions.Add("SubSkill = $subSkill");
            cmd.Parameters.AddWithValue("$subSkill", subSkill);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            conditions.Add("(StemText LIKE $search OR SubSkill LIKE $search OR InstructionText LIKE $search OR SourcePdfName LIKE $search)");
            cmd.Parameters.AddWithValue("$search", $"%{searchText.Trim()}%");
        }

        string whereClause = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
        cmd.CommandText = $"""
            SELECT Id, StimulusId, Domain, SubSkill, DifficultyTier, IrtDifficultyB,
                   InstructionHeader, InstructionText, StemText, DiagramPath,
                   CorrectOptionLabel, ExplanationText, SourcePdfName, CreatedAt
            FROM Questions
            {whereClause}
            ORDER BY Id DESC;
            """;

        var questions = new List<Question>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var q = ReadQuestion(reader);
            if (q.StimulusId.HasValue && stimuliMap.TryGetValue(q.StimulusId.Value, out var stim))
                q.Stimulus = stim;
            if (optionsMap.TryGetValue(q.Id, out var opts))
                q.Options = opts;
            questions.Add(q);
        }

        return questions;
    }

    public async Task<Question?> GetQuestionByIdAsync(long id, CancellationToken ct = default)
    {
        var list = await GetQuestionsByIdsAsync([id], ct);
        return list.FirstOrDefault();
    }

    public async Task<List<Question>> GetQuestionsByIdsAsync(IEnumerable<long> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct().ToList();
        if (idList.Count == 0) return new List<Question>();

        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        var stimuliMap = await LoadStimuliMapAsync(conn, ct);
        var optionsMap = await LoadOptionsMapAsync(conn, ct);

        await using var cmd = conn.CreateCommand();
        var paramNames = new List<string>(idList.Count);
        for (int i = 0; i < idList.Count; i++)
        {
            string pName = $"$id{i}";
            paramNames.Add(pName);
            cmd.Parameters.AddWithValue(pName, idList[i]);
        }

        cmd.CommandText = $"""
            SELECT Id, StimulusId, Domain, SubSkill, DifficultyTier, IrtDifficultyB,
                   InstructionHeader, InstructionText, StemText, DiagramPath,
                   CorrectOptionLabel, ExplanationText, SourcePdfName, CreatedAt
            FROM Questions
            WHERE Id IN ({string.Join(",", paramNames)});
            """;

        var questions = new List<Question>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var q = ReadQuestion(reader);
            if (q.StimulusId.HasValue && stimuliMap.TryGetValue(q.StimulusId.Value, out var stim))
                q.Stimulus = stim;
            if (optionsMap.TryGetValue(q.Id, out var opts))
                q.Options = opts;
            questions.Add(q);
        }
        return questions;
    }

    public async Task<HashSet<long>> GetRecentlyAttemptedQuestionIdsAsync(int recentSessionCount = 3, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT DISTINCT QuestionId
            FROM SessionResponses
            WHERE SessionId IN (
                SELECT Id FROM ExamSessions ORDER BY StartedAt DESC LIMIT $limit
            );
            """;
        cmd.Parameters.AddWithValue("$limit", recentSessionCount);

        var set = new HashSet<long>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            set.Add(reader.GetInt64(0));
        }
        return set;
    }

    public async Task<long> SaveStimulusAsync(Stimulus stimulus, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Stimuli (Type, Title, ContentArabic, MediaPath, PreReadSeconds)
            VALUES ($type, $title, $content, $mediaPath, $preRead);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$type", (int)stimulus.Type);
        cmd.Parameters.AddWithValue("$title", stimulus.Title);
        cmd.Parameters.AddWithValue("$content", stimulus.ContentArabic);
        cmd.Parameters.AddWithValue("$mediaPath", (object?)stimulus.MediaPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$preRead", stimulus.PreReadSeconds);

        long id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        stimulus.Id = id;
        return id;
    }

    public async Task<long> SaveQuestionAsync(Question question, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        if (question.Stimulus is not null && question.StimulusId is null)
        {
            await using var stimCmd = conn.CreateCommand();
            stimCmd.Transaction = tx;
            stimCmd.CommandText = """
                INSERT INTO Stimuli (Type, Title, ContentArabic, MediaPath, PreReadSeconds)
                VALUES ($type, $title, $content, $mediaPath, $preRead);
                SELECT last_insert_rowid();
                """;
            stimCmd.Parameters.AddWithValue("$type", (int)question.Stimulus.Type);
            stimCmd.Parameters.AddWithValue("$title", question.Stimulus.Title);
            stimCmd.Parameters.AddWithValue("$content", question.Stimulus.ContentArabic);
            stimCmd.Parameters.AddWithValue("$mediaPath", (object?)question.Stimulus.MediaPath ?? DBNull.Value);
            stimCmd.Parameters.AddWithValue("$preRead", question.Stimulus.PreReadSeconds);

            long stimId = Convert.ToInt64(await stimCmd.ExecuteScalarAsync(ct));
            question.Stimulus.Id = stimId;
            question.StimulusId = stimId;
        }

        await using var qCmd = conn.CreateCommand();
        qCmd.Transaction = tx;
        qCmd.CommandText = """
            INSERT INTO Questions (
                StimulusId, Domain, SubSkill, DifficultyTier, IrtDifficultyB,
                InstructionHeader, InstructionText, StemText, DiagramPath,
                CorrectOptionLabel, ExplanationText, SourcePdfName, CreatedAt
            ) VALUES (
                $stimId, $domain, $subSkill, $tier, $irtB,
                $header, $instr, $stem, $diagram,
                $correct, $explanation, $sourcePdf, $createdAt
            );
            SELECT last_insert_rowid();
            """;
        qCmd.Parameters.AddWithValue("$stimId", (object?)question.StimulusId ?? DBNull.Value);
        qCmd.Parameters.AddWithValue("$domain", question.Domain);
        qCmd.Parameters.AddWithValue("$subSkill", question.SubSkill);
        qCmd.Parameters.AddWithValue("$tier", Math.Clamp(question.DifficultyTier, 1, 5));
        qCmd.Parameters.AddWithValue("$irtB", question.IrtDifficultyB);
        qCmd.Parameters.AddWithValue("$header", question.InstructionHeader);
        qCmd.Parameters.AddWithValue("$instr", question.InstructionText);
        qCmd.Parameters.AddWithValue("$stem", question.StemText);
        qCmd.Parameters.AddWithValue("$diagram", (object?)question.DiagramPath ?? DBNull.Value);
        qCmd.Parameters.AddWithValue("$correct", question.CorrectOptionLabel);
        qCmd.Parameters.AddWithValue("$explanation", question.ExplanationText);
        qCmd.Parameters.AddWithValue("$sourcePdf", (object?)question.SourcePdfName ?? DBNull.Value);
        qCmd.Parameters.AddWithValue("$createdAt", question.CreatedAt.ToString("O", CultureInfo.InvariantCulture));

        long qId = Convert.ToInt64(await qCmd.ExecuteScalarAsync(ct));
        question.Id = qId;

        foreach (var opt in question.Options.OrderBy(o => o.OptionOrder))
        {
            await using var oCmd = conn.CreateCommand();
            oCmd.Transaction = tx;
            oCmd.CommandText = """
                INSERT INTO Options (QuestionId, Label, OptionOrder, OptionText)
                VALUES ($qId, $label, $order, $text);
                SELECT last_insert_rowid();
                """;
            oCmd.Parameters.AddWithValue("$qId", qId);
            oCmd.Parameters.AddWithValue("$label", opt.Label);
            oCmd.Parameters.AddWithValue("$order", opt.OptionOrder);
            oCmd.Parameters.AddWithValue("$text", opt.OptionText);
            opt.QuestionId = qId;
            opt.Id = Convert.ToInt64(await oCmd.ExecuteScalarAsync(ct));
        }

        await tx.CommitAsync(ct);
        return qId;
    }

    public async Task UpdateQuestionAsync(Question question, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using var qCmd = conn.CreateCommand();
        qCmd.Transaction = tx;
        qCmd.CommandText = """
            UPDATE Questions
            SET StimulusId = $stimId,
                Domain = $domain,
                SubSkill = $subSkill,
                DifficultyTier = $tier,
                IrtDifficultyB = $irtB,
                InstructionHeader = $header,
                InstructionText = $instr,
                StemText = $stem,
                DiagramPath = $diagram,
                CorrectOptionLabel = $correct,
                ExplanationText = $explanation,
                SourcePdfName = $sourcePdf
            WHERE Id = $id;
            """;
        qCmd.Parameters.AddWithValue("$id", question.Id);
        qCmd.Parameters.AddWithValue("$stimId", (object?)question.StimulusId ?? DBNull.Value);
        qCmd.Parameters.AddWithValue("$domain", question.Domain);
        qCmd.Parameters.AddWithValue("$subSkill", question.SubSkill);
        qCmd.Parameters.AddWithValue("$tier", Math.Clamp(question.DifficultyTier, 1, 5));
        qCmd.Parameters.AddWithValue("$irtB", question.IrtDifficultyB);
        qCmd.Parameters.AddWithValue("$header", question.InstructionHeader);
        qCmd.Parameters.AddWithValue("$instr", question.InstructionText);
        qCmd.Parameters.AddWithValue("$stem", question.StemText);
        qCmd.Parameters.AddWithValue("$diagram", (object?)question.DiagramPath ?? DBNull.Value);
        qCmd.Parameters.AddWithValue("$correct", question.CorrectOptionLabel);
        qCmd.Parameters.AddWithValue("$explanation", question.ExplanationText);
        qCmd.Parameters.AddWithValue("$sourcePdf", (object?)question.SourcePdfName ?? DBNull.Value);
        await qCmd.ExecuteNonQueryAsync(ct);

        foreach (var opt in question.Options.OrderBy(o => o.OptionOrder))
        {
            if (opt.Id > 0)
            {
                await using var uCmd = conn.CreateCommand();
                uCmd.Transaction = tx;
                uCmd.CommandText = "UPDATE Options SET Label = $label, OptionOrder = $order, OptionText = $text WHERE Id = $id;";
                uCmd.Parameters.AddWithValue("$id", opt.Id);
                uCmd.Parameters.AddWithValue("$label", opt.Label);
                uCmd.Parameters.AddWithValue("$order", opt.OptionOrder);
                uCmd.Parameters.AddWithValue("$text", opt.OptionText);
                await uCmd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                await using var iCmd = conn.CreateCommand();
                iCmd.Transaction = tx;
                iCmd.CommandText = """
                    INSERT INTO Options (QuestionId, Label, OptionOrder, OptionText)
                    VALUES ($qId, $label, $order, $text);
                    SELECT last_insert_rowid();
                    """;
                iCmd.Parameters.AddWithValue("$qId", question.Id);
                iCmd.Parameters.AddWithValue("$label", opt.Label);
                iCmd.Parameters.AddWithValue("$order", opt.OptionOrder);
                iCmd.Parameters.AddWithValue("$text", opt.OptionText);
                opt.QuestionId = question.Id;
                opt.Id = Convert.ToInt64(await iCmd.ExecuteScalarAsync(ct));
            }
        }

        await tx.CommitAsync(ct);
    }

    public async Task DeleteQuestionAsync(long questionId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Questions WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", questionId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> DeleteQuestionsBySourceAsync(string sourcePdfName, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Questions WHERE SourcePdfName = $src;";
        cmd.Parameters.AddWithValue("$src", sourcePdfName);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<string>> GetDistinctSourcesAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT SourcePdfName FROM Questions WHERE SourcePdfName IS NOT NULL AND SourcePdfName <> '' ORDER BY SourcePdfName;";
        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(reader.GetString(0));
        return list;
    }

    private static async Task<Dictionary<long, Stimulus>> LoadStimuliMapAsync(SqliteConnection conn, CancellationToken ct)
    {
        var map = new Dictionary<long, Stimulus>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Type, Title, ContentArabic, MediaPath, PreReadSeconds FROM Stimuli;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var s = ReadStimulus(reader);
            map[s.Id] = s;
        }
        return map;
    }

    private static async Task<Dictionary<long, List<QuestionOption>>> LoadOptionsMapAsync(SqliteConnection conn, CancellationToken ct)
    {
        var map = new Dictionary<long, List<QuestionOption>>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, QuestionId, Label, OptionOrder, OptionText FROM Options ORDER BY QuestionId, OptionOrder;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var opt = new QuestionOption
            {
                Id = reader.GetInt64(0),
                QuestionId = reader.GetInt64(1),
                Label = reader.GetString(2),
                OptionOrder = reader.GetInt32(3),
                OptionText = reader.GetString(4)
            };
            if (!map.TryGetValue(opt.QuestionId, out var list))
            {
                list = new List<QuestionOption>(4);
                map[opt.QuestionId] = list;
            }
            list.Add(opt);
        }
        return map;
    }

    private static Stimulus ReadStimulus(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Type = (StimulusType)reader.GetInt32(1),
        Title = reader.GetString(2),
        ContentArabic = reader.GetString(3),
        MediaPath = reader.IsDBNull(4) ? null : reader.GetString(4),
        PreReadSeconds = reader.GetInt32(5)
    };

    private static Question ReadQuestion(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        StimulusId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
        Domain = reader.GetString(2),
        SubSkill = reader.GetString(3),
        DifficultyTier = reader.GetInt32(4),
        IrtDifficultyB = reader.GetDouble(5),
        InstructionHeader = reader.GetString(6),
        InstructionText = reader.GetString(7),
        StemText = reader.GetString(8),
        DiagramPath = reader.IsDBNull(9) ? null : reader.GetString(9),
        CorrectOptionLabel = reader.GetString(10),
        ExplanationText = reader.GetString(11),
        SourcePdfName = reader.IsDBNull(12) ? null : reader.GetString(12),
        CreatedAt = DateTime.TryParse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt
            : DateTime.UtcNow
    };
}
