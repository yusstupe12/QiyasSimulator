using System.Globalization;
using Microsoft.Data.Sqlite;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Data.Repositories;

public sealed class ExamSessionRepository : IExamSessionRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public ExamSessionRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<long> CreateSessionAsync(ExamSession session, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ExamSessions (BlueprintId, ExamineeName, Mode, StartedAt, CompletedAt, CurrentPhase, CurrentSectionOrder)
            VALUES ($bpId, $name, $mode, $startedAt, $completedAt, $phase, $secOrder);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$bpId", session.BlueprintId);
        cmd.Parameters.AddWithValue("$name", session.ExamineeName);
        cmd.Parameters.AddWithValue("$mode", (int)session.Mode);
        cmd.Parameters.AddWithValue("$startedAt", session.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$completedAt", session.CompletedAt.HasValue
            ? session.CompletedAt.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$phase", (int)session.CurrentPhase);
        cmd.Parameters.AddWithValue("$secOrder", session.CurrentSectionOrder);

        long id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        session.Id = id;
        return id;
    }

    public async Task UpdateSessionStateAsync(ExamSession session, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ExamSessions
            SET CompletedAt = $completedAt,
                CurrentPhase = $phase,
                CurrentSectionOrder = $secOrder
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", session.Id);
        cmd.Parameters.AddWithValue("$completedAt", session.CompletedAt.HasValue
            ? session.CompletedAt.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$phase", (int)session.CurrentPhase);
        cmd.Parameters.AddWithValue("$secOrder", session.CurrentSectionOrder);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveResponsesBatchAsync(long sessionId, IEnumerable<SessionResponse> responses, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        foreach (var r in responses)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO SessionResponses (
                    SessionId, SectionOrder, QuestionId, QuestionOrder,
                    SelectedOptionId, FirstSelectedOptionId, IsFlagged, Visited,
                    ScrolledToBottom, AudioPlayed, TimeSpentMs, AnswerChangeCount
                ) VALUES (
                    $sessionId, $secOrder, $qId, $qOrder,
                    $selId, $firstSelId, $flagged, $visited,
                    $scrolled, $audio, $timeMs, $changes
                );
                """;
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$secOrder", r.SectionOrder);
            cmd.Parameters.AddWithValue("$qId", r.QuestionId);
            cmd.Parameters.AddWithValue("$qOrder", r.QuestionOrder);
            cmd.Parameters.AddWithValue("$selId", (object?)r.SelectedOptionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$firstSelId", (object?)r.FirstSelectedOptionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$flagged", r.IsFlagged ? 1 : 0);
            cmd.Parameters.AddWithValue("$visited", r.Visited ? 1 : 0);
            cmd.Parameters.AddWithValue("$scrolled", r.ScrolledToBottom ? 1 : 0);
            cmd.Parameters.AddWithValue("$audio", r.AudioPlayed ? 1 : 0);
            cmd.Parameters.AddWithValue("$timeMs", r.TimeSpentMs);
            cmd.Parameters.AddWithValue("$changes", r.AnswerChangeCount);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    public async Task<List<ExamSession>> GetCompletedSessionsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.BlueprintId, b.Name, s.ExamineeName, s.Mode,
                   s.StartedAt, s.CompletedAt, s.CurrentPhase, s.CurrentSectionOrder
            FROM ExamSessions s
            INNER JOIN ExamBlueprints b ON b.Id = s.BlueprintId
            WHERE s.CompletedAt IS NOT NULL
            ORDER BY s.StartedAt DESC;
            """;

        var list = new List<ExamSession>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadSession(reader));
        }
        return list;
    }

    public async Task<ExamSession?> GetSessionByIdAsync(long sessionId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.Id, s.BlueprintId, b.Name, s.ExamineeName, s.Mode,
                   s.StartedAt, s.CompletedAt, s.CurrentPhase, s.CurrentSectionOrder
            FROM ExamSessions s
            INNER JOIN ExamBlueprints b ON b.Id = s.BlueprintId
            WHERE s.Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadSession(reader) : null;
    }

    public async Task<List<SessionResponse>> GetSessionResponsesAsync(long sessionId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, SessionId, SectionOrder, QuestionId, QuestionOrder,
                   SelectedOptionId, FirstSelectedOptionId, IsFlagged, Visited,
                   ScrolledToBottom, AudioPlayed, TimeSpentMs, AnswerChangeCount
            FROM SessionResponses
            WHERE SessionId = $id
            ORDER BY SectionOrder, QuestionOrder;
            """;
        cmd.Parameters.AddWithValue("$id", sessionId);

        var list = new List<SessionResponse>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new SessionResponse
            {
                Id = reader.GetInt64(0),
                SessionId = reader.GetInt64(1),
                SectionOrder = reader.GetInt32(2),
                QuestionId = reader.GetInt64(3),
                QuestionOrder = reader.GetInt32(4),
                SelectedOptionId = reader.IsDBNull(5) ? null : reader.GetInt64(5),
                FirstSelectedOptionId = reader.IsDBNull(6) ? null : reader.GetInt64(6),
                IsFlagged = reader.GetInt32(7) != 0,
                Visited = reader.GetInt32(8) != 0,
                ScrolledToBottom = reader.GetInt32(9) != 0,
                AudioPlayed = reader.GetInt32(10) != 0,
                TimeSpentMs = reader.GetInt64(11),
                AnswerChangeCount = reader.GetInt32(12)
            });
        }
        return list;
    }

    private static ExamSession ReadSession(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        BlueprintId = reader.GetInt64(1),
        BlueprintName = reader.GetString(2),
        ExamineeName = reader.GetString(3),
        Mode = (ExamMode)reader.GetInt32(4),
        StartedAt = DateTime.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var s)
            ? s
            : DateTime.UtcNow,
        CompletedAt = reader.IsDBNull(6)
            ? null
            : DateTime.TryParse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var c)
                ? c
                : null,
        CurrentPhase = (ExamPhase)reader.GetInt32(7),
        CurrentSectionOrder = reader.GetInt32(8)
    };
}
