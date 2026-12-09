using Microsoft.Data.Sqlite;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Data.Repositories;

public sealed class BlueprintRepository : IBlueprintRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public BlueprintRepository(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<List<ExamBlueprint>> GetAllBlueprintsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);

        var blueprints = new List<ExamBlueprint>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, Name, Description, TutorialMinutes, SurveyMinutes, IsAdaptiveMst FROM ExamBlueprints ORDER BY Id;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                blueprints.Add(new ExamBlueprint
                {
                    Id = reader.GetInt64(0),
                    Name = reader.GetString(1),
                    Description = reader.GetString(2),
                    TutorialMinutes = reader.GetInt32(3),
                    SurveyMinutes = reader.GetInt32(4),
                    IsAdaptiveMst = reader.GetInt32(5) != 0
                });
            }
        }

        var sectionMap = new Dictionary<long, List<BlueprintSection>>();
        await using (var secCmd = conn.CreateCommand())
        {
            secCmd.CommandText = """
                SELECT Id, BlueprintId, SectionOrder, Title, SectionType, DurationMinutes,
                       QuestionCount, AllowFormulas, AllowReview, DomainFilterJson
                FROM BlueprintSections
                ORDER BY BlueprintId, SectionOrder;
                """;
            await using var reader = await secCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var sec = new BlueprintSection
                {
                    Id = reader.GetInt64(0),
                    BlueprintId = reader.GetInt64(1),
                    SectionOrder = reader.GetInt32(2),
                    Title = reader.GetString(3),
                    SectionType = (SectionType)reader.GetInt32(4),
                    DurationMinutes = reader.GetInt32(5),
                    QuestionCount = reader.GetInt32(6),
                    AllowFormulas = reader.GetInt32(7) != 0,
                    AllowReview = reader.GetInt32(8) != 0,
                    DomainFilterJson = reader.GetString(9)
                };

                if (!sectionMap.TryGetValue(sec.BlueprintId, out var list))
                {
                    list = new List<BlueprintSection>();
                    sectionMap[sec.BlueprintId] = list;
                }
                list.Add(sec);
            }
        }

        foreach (var bp in blueprints)
        {
            if (sectionMap.TryGetValue(bp.Id, out var sections))
                bp.Sections = sections;
        }

        return blueprints;
    }

    public async Task<ExamBlueprint?> GetBlueprintByIdAsync(long id, CancellationToken ct = default)
    {
        var all = await GetAllBlueprintsAsync(ct);
        return all.FirstOrDefault(b => b.Id == id);
    }

    public async Task<long> SaveBlueprintAsync(ExamBlueprint blueprint, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        await using var bpCmd = conn.CreateCommand();
        bpCmd.Transaction = tx;
        bpCmd.CommandText = """
            INSERT INTO ExamBlueprints (Name, Description, TutorialMinutes, SurveyMinutes, IsAdaptiveMst)
            VALUES ($name, $desc, $tut, $surv, $mst);
            SELECT last_insert_rowid();
            """;
        bpCmd.Parameters.AddWithValue("$name", blueprint.Name);
        bpCmd.Parameters.AddWithValue("$desc", blueprint.Description);
        bpCmd.Parameters.AddWithValue("$tut", blueprint.TutorialMinutes);
        bpCmd.Parameters.AddWithValue("$surv", blueprint.SurveyMinutes);
        bpCmd.Parameters.AddWithValue("$mst", blueprint.IsAdaptiveMst ? 1 : 0);

        long bpId = Convert.ToInt64(await bpCmd.ExecuteScalarAsync(ct));
        blueprint.Id = bpId;

        foreach (var sec in blueprint.Sections.OrderBy(s => s.SectionOrder))
        {
            await using var secCmd = conn.CreateCommand();
            secCmd.Transaction = tx;
            secCmd.CommandText = """
                INSERT INTO BlueprintSections (
                    BlueprintId, SectionOrder, Title, SectionType, DurationMinutes,
                    QuestionCount, AllowFormulas, AllowReview, DomainFilterJson
                ) VALUES (
                    $bpId, $order, $title, $type, $dur,
                    $count, $formulas, $review, $filter
                );
                SELECT last_insert_rowid();
                """;
            secCmd.Parameters.AddWithValue("$bpId", bpId);
            secCmd.Parameters.AddWithValue("$order", sec.SectionOrder);
            secCmd.Parameters.AddWithValue("$title", sec.Title);
            secCmd.Parameters.AddWithValue("$type", (int)sec.SectionType);
            secCmd.Parameters.AddWithValue("$dur", sec.DurationMinutes);
            secCmd.Parameters.AddWithValue("$count", sec.QuestionCount);
            secCmd.Parameters.AddWithValue("$formulas", sec.AllowFormulas ? 1 : 0);
            secCmd.Parameters.AddWithValue("$review", sec.AllowReview ? 1 : 0);
            secCmd.Parameters.AddWithValue("$filter", sec.DomainFilterJson);

            sec.BlueprintId = bpId;
            sec.Id = Convert.ToInt64(await secCmd.ExecuteScalarAsync(ct));
        }

        await tx.CommitAsync(ct);
        return bpId;
    }

    public async Task DeleteBlueprintAsync(long blueprintId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ExamBlueprints WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", blueprintId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
