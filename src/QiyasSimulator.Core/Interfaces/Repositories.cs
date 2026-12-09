using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Core.Interfaces;

public interface IDataPathProvider
{
    string DataRootDirectory { get; }
    string DatabasePath { get; }
    string DiagramsDirectory { get; }
    string AudioDirectory { get; }
    string TempWorkspaceDirectory { get; }
    string ResolveAssetFullPath(string? relativeOrFullPath);
    string MakeRelativeAssetPath(string fullPath);
}

public interface IQuestionBankRepository
{
    Task<List<Question>> GetAllQuestionsAsync(string? domain = null, string? subSkill = null, string? searchText = null, CancellationToken ct = default);
    Task<Question?> GetQuestionByIdAsync(long id, CancellationToken ct = default);
    Task<List<Question>> GetQuestionsByIdsAsync(IEnumerable<long> ids, CancellationToken ct = default);
    Task<List<Stimulus>> GetAllStimuliAsync(CancellationToken ct = default);
    Task<HashSet<long>> GetRecentlyAttemptedQuestionIdsAsync(int recentSessionCount = 3, CancellationToken ct = default);
    Task<long> SaveStimulusAsync(Stimulus stimulus, CancellationToken ct = default);
    Task<long> SaveQuestionAsync(Question question, CancellationToken ct = default);
    Task UpdateQuestionAsync(Question question, CancellationToken ct = default);
    Task DeleteQuestionAsync(long questionId, CancellationToken ct = default);
    Task<int> DeleteQuestionsBySourceAsync(string sourcePdfName, CancellationToken ct = default);
    Task<List<string>> GetDistinctSourcesAsync(CancellationToken ct = default);
    Task<int> GetQuestionCountAsync(CancellationToken ct = default);
}

public interface IBlueprintRepository
{
    Task<List<ExamBlueprint>> GetAllBlueprintsAsync(CancellationToken ct = default);
    Task<ExamBlueprint?> GetBlueprintByIdAsync(long id, CancellationToken ct = default);
    Task<long> SaveBlueprintAsync(ExamBlueprint blueprint, CancellationToken ct = default);
    Task DeleteBlueprintAsync(long blueprintId, CancellationToken ct = default);
}

public interface IExamSessionRepository
{
    Task<long> CreateSessionAsync(ExamSession session, CancellationToken ct = default);
    Task UpdateSessionStateAsync(ExamSession session, CancellationToken ct = default);
    Task SaveResponsesBatchAsync(long sessionId, IEnumerable<SessionResponse> responses, CancellationToken ct = default);
    Task<List<ExamSession>> GetCompletedSessionsAsync(CancellationToken ct = default);
    Task<ExamSession?> GetSessionByIdAsync(long sessionId, CancellationToken ct = default);
    Task<List<SessionResponse>> GetSessionResponsesAsync(long sessionId, CancellationToken ct = default);
}

public interface IAppSettingsRepository
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
}

public interface IAudioPlaybackService : IDisposable
{
    bool IsPlaying { get; }
    event EventHandler<double>? ProgressChanged;
    event EventHandler? PlaybackCompleted;
    void PlaySingleShot(string audioFilePath);
    void PlayTestClip(string audioFilePath);
    void Stop();
}
