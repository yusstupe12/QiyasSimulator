namespace QiyasSimulator.Data;

public sealed class DatabaseInitializer
{
    private readonly SqliteConnectionFactory _connectionFactory;

    public DatabaseInitializer(SqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.CreateOpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;

            CREATE TABLE IF NOT EXISTS AppSettings (
                Key TEXT PRIMARY KEY,
                Value TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS Stimuli (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Type INTEGER NOT NULL DEFAULT 0,
                Title TEXT NOT NULL DEFAULT '',
                ContentArabic TEXT NOT NULL DEFAULT '',
                MediaPath TEXT NULL,
                PreReadSeconds INTEGER NOT NULL DEFAULT 15
            );

            CREATE TABLE IF NOT EXISTS Questions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                StimulusId INTEGER NULL,
                Domain TEXT NOT NULL,
                SubSkill TEXT NOT NULL,
                DifficultyTier INTEGER NOT NULL DEFAULT 3,
                IrtDifficultyB REAL NOT NULL DEFAULT 0.0,
                InstructionHeader TEXT NOT NULL DEFAULT 'أسئلة الاختيار من متعدد',
                InstructionText TEXT NOT NULL DEFAULT '',
                StemText TEXT NOT NULL,
                DiagramPath TEXT NULL,
                CorrectOptionLabel TEXT NOT NULL,
                ExplanationText TEXT NOT NULL DEFAULT '',
                SourcePdfName TEXT NULL,
                CreatedAt TEXT NOT NULL,
                FOREIGN KEY (StimulusId) REFERENCES Stimuli(Id) ON DELETE SET NULL
            );

            CREATE TABLE IF NOT EXISTS Options (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                QuestionId INTEGER NOT NULL,
                Label TEXT NOT NULL,
                OptionOrder INTEGER NOT NULL,
                OptionText TEXT NOT NULL,
                FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS ExamBlueprints (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Description TEXT NOT NULL DEFAULT '',
                TutorialMinutes INTEGER NOT NULL DEFAULT 10,
                SurveyMinutes INTEGER NOT NULL DEFAULT 5,
                IsAdaptiveMst INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS BlueprintSections (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                BlueprintId INTEGER NOT NULL,
                SectionOrder INTEGER NOT NULL,
                Title TEXT NOT NULL,
                SectionType INTEGER NOT NULL DEFAULT 0,
                DurationMinutes INTEGER NOT NULL DEFAULT 25,
                QuestionCount INTEGER NOT NULL DEFAULT 24,
                AllowFormulas INTEGER NOT NULL DEFAULT 0,
                AllowReview INTEGER NOT NULL DEFAULT 1,
                DomainFilterJson TEXT NOT NULL DEFAULT '{}',
                FOREIGN KEY (BlueprintId) REFERENCES ExamBlueprints(Id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS ExamSessions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                BlueprintId INTEGER NOT NULL,
                ExamineeName TEXT NOT NULL,
                Mode INTEGER NOT NULL DEFAULT 0,
                StartedAt TEXT NOT NULL,
                CompletedAt TEXT NULL,
                CurrentPhase INTEGER NOT NULL DEFAULT 1,
                CurrentSectionOrder INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (BlueprintId) REFERENCES ExamBlueprints(Id) ON DELETE RESTRICT
            );

            CREATE TABLE IF NOT EXISTS SessionResponses (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId INTEGER NOT NULL,
                SectionOrder INTEGER NOT NULL,
                QuestionId INTEGER NOT NULL,
                QuestionOrder INTEGER NOT NULL,
                SelectedOptionId INTEGER NULL,
                FirstSelectedOptionId INTEGER NULL,
                IsFlagged INTEGER NOT NULL DEFAULT 0,
                Visited INTEGER NOT NULL DEFAULT 0,
                ScrolledToBottom INTEGER NOT NULL DEFAULT 0,
                AudioPlayed INTEGER NOT NULL DEFAULT 0,
                TimeSpentMs INTEGER NOT NULL DEFAULT 0,
                AnswerChangeCount INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (SessionId) REFERENCES ExamSessions(Id) ON DELETE CASCADE,
                FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE CASCADE,
                FOREIGN KEY (SelectedOptionId) REFERENCES Options(Id) ON DELETE SET NULL,
                FOREIGN KEY (FirstSelectedOptionId) REFERENCES Options(Id) ON DELETE SET NULL
            );

            CREATE INDEX IF NOT EXISTS IX_Questions_Domain_SubSkill ON Questions(Domain, SubSkill);
            CREATE INDEX IF NOT EXISTS IX_Questions_StimulusId ON Questions(StimulusId);
            CREATE INDEX IF NOT EXISTS IX_Options_QuestionId ON Options(QuestionId);
            CREATE INDEX IF NOT EXISTS IX_BlueprintSections_BlueprintId ON BlueprintSections(BlueprintId, SectionOrder);
            CREATE INDEX IF NOT EXISTS IX_SessionResponses_SessionId ON SessionResponses(SessionId, SectionOrder, QuestionOrder);
            """;

        await cmd.ExecuteNonQueryAsync(ct);
    }
}
