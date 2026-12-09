using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Core.Engine;

public sealed class TelemetryCalculator
{
    public ExamDiagnosticReport BuildReport(
        ExamSession session,
        ExamBlueprint blueprint,
        IReadOnlyList<RuntimeSectionState> sections)
    {
        var reviews = new List<QuestionReviewDetail>();
        var sectionDiagnostics = new List<SectionDiagnostic>();
        var changes = new AnswerChangeMatrix();

        foreach (var sec in sections.OrderBy(s => s.Section.SectionOrder))
        {
            int secCorrect = 0;
            int secAnswered = 0;
            long secTimeMs = 0;

            foreach (var item in sec.Questions.OrderBy(q => q.QuestionOrder))
            {
                var q = item.Question;
                var selectedOpt = item.SelectedOptionId.HasValue
                    ? q.Options.FirstOrDefault(o => o.Id == item.SelectedOptionId.Value)
                    : null;
                var firstOpt = item.FirstSelectedOptionId.HasValue
                    ? q.Options.FirstOrDefault(o => o.Id == item.FirstSelectedOptionId.Value)
                    : null;
                var correctOpt = q.Options.FirstOrDefault(o =>
                    string.Equals(o.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase));

                bool isUnanswered = selectedOpt is null;
                bool isCorrect = !isUnanswered &&
                                 string.Equals(selectedOpt!.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase);

                if (!isUnanswered) secAnswered++;
                if (isCorrect) secCorrect++;
                secTimeMs += item.TimeSpentMs;

                // Answer-change matrix tracking (compare first selected vs. final selected)
                if (item.AnswerChangeCount > 0 && firstOpt is not null && selectedOpt is not null && firstOpt.Id != selectedOpt.Id)
                {
                    bool firstWasCorrect = string.Equals(firstOpt.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase);
                    if (!firstWasCorrect && isCorrect)
                        changes.WrongToRight++;
                    else if (firstWasCorrect && !isCorrect)
                        changes.RightToWrong++;
                    else if (!firstWasCorrect && !isCorrect)
                        changes.WrongToWrong++;
                }

                reviews.Add(new QuestionReviewDetail
                {
                    SectionOrder = sec.Section.SectionOrder,
                    SectionTitle = sec.Section.Title,
                    QuestionOrder = item.QuestionOrder,
                    Question = q,
                    SelectedOptionLabel = selectedOpt?.Label,
                    SelectedOptionText = selectedOpt?.OptionText,
                    FirstSelectedOptionLabel = firstOpt?.Label,
                    CorrectOptionLabel = q.CorrectOptionLabel,
                    CorrectOptionText = correctOpt?.OptionText ?? string.Empty,
                    IsCorrect = isCorrect,
                    IsUnanswered = isUnanswered,
                    IsFlagged = item.IsFlagged,
                    TimeSpentSeconds = Math.Round(item.TimeSpentMs / 1000.0, 1),
                    AnswerChangeCount = item.AnswerChangeCount
                });
            }

            sectionDiagnostics.Add(new SectionDiagnostic
            {
                SectionOrder = sec.Section.SectionOrder,
                SectionTitle = sec.Section.Title,
                SectionType = sec.Section.SectionType,
                TotalQuestions = sec.Questions.Count,
                AnsweredCount = secAnswered,
                CorrectCount = secCorrect,
                AverageTimeSeconds = sec.Questions.Count > 0
                    ? Math.Round(secTimeMs / 1000.0 / sec.Questions.Count, 1)
                    : 0,
                MstBand = sec.AssignedBand
            });
        }

        return FinalizeReport(session, blueprint.Name, reviews, sectionDiagnostics, changes);
    }

    public ExamDiagnosticReport BuildReportFromPersisted(
        ExamSession session,
        ExamBlueprint? blueprint,
        IReadOnlyList<SessionResponse> responses,
        IReadOnlyDictionary<long, Question> questionMap)
    {
        var reviews = new List<QuestionReviewDetail>();
        var changes = new AnswerChangeMatrix();

        var sectionTitleMap = blueprint?.Sections.ToDictionary(s => s.SectionOrder, s => (s.Title, s.SectionType))
                              ?? new Dictionary<int, (string, SectionType)>();

        foreach (var resp in responses.OrderBy(r => r.SectionOrder).ThenBy(r => r.QuestionOrder))
        {
            if (!questionMap.TryGetValue(resp.QuestionId, out var q))
                continue;

            var selectedOpt = resp.SelectedOptionId.HasValue
                ? q.Options.FirstOrDefault(o => o.Id == resp.SelectedOptionId.Value)
                : null;
            var firstOpt = resp.FirstSelectedOptionId.HasValue
                ? q.Options.FirstOrDefault(o => o.Id == resp.FirstSelectedOptionId.Value)
                : null;
            var correctOpt = q.Options.FirstOrDefault(o =>
                string.Equals(o.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase));

            bool isUnanswered = selectedOpt is null;
            bool isCorrect = !isUnanswered &&
                             string.Equals(selectedOpt!.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase);

            if (resp.AnswerChangeCount > 0 && firstOpt is not null && selectedOpt is not null && firstOpt.Id != selectedOpt.Id)
            {
                bool firstWasCorrect = string.Equals(firstOpt.Label, q.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase);
                if (!firstWasCorrect && isCorrect)
                    changes.WrongToRight++;
                else if (firstWasCorrect && !isCorrect)
                    changes.RightToWrong++;
                else if (!firstWasCorrect && !isCorrect)
                    changes.WrongToWrong++;
            }

            string secTitle = sectionTitleMap.TryGetValue(resp.SectionOrder, out var info)
                ? info.Item1
                : $"القسم {resp.SectionOrder}";

            reviews.Add(new QuestionReviewDetail
            {
                SectionOrder = resp.SectionOrder,
                SectionTitle = secTitle,
                QuestionOrder = resp.QuestionOrder,
                Question = q,
                SelectedOptionLabel = selectedOpt?.Label,
                SelectedOptionText = selectedOpt?.OptionText,
                FirstSelectedOptionLabel = firstOpt?.Label,
                CorrectOptionLabel = q.CorrectOptionLabel,
                CorrectOptionText = correctOpt?.OptionText ?? string.Empty,
                IsCorrect = isCorrect,
                IsUnanswered = isUnanswered,
                IsFlagged = resp.IsFlagged,
                TimeSpentSeconds = Math.Round(resp.TimeSpentMs / 1000.0, 1),
                AnswerChangeCount = resp.AnswerChangeCount
            });
        }

        var sectionDiagnostics = reviews
            .GroupBy(r => r.SectionOrder)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var secType = sectionTitleMap.TryGetValue(g.Key, out var info) ? info.Item2 : SectionType.Standard;
                return new SectionDiagnostic
                {
                    SectionOrder = g.Key,
                    SectionTitle = g.First().SectionTitle,
                    SectionType = secType,
                    TotalQuestions = g.Count(),
                    AnsweredCount = g.Count(r => !r.IsUnanswered),
                    CorrectCount = g.Count(r => r.IsCorrect),
                    AverageTimeSeconds = g.Any() ? Math.Round(g.Average(r => r.TimeSpentSeconds), 1) : 0
                };
            })
            .ToList();

        return FinalizeReport(session, blueprint?.Name ?? session.BlueprintName, reviews, sectionDiagnostics, changes);
    }

    private static ExamDiagnosticReport FinalizeReport(
        ExamSession session,
        string blueprintName,
        List<QuestionReviewDetail> reviews,
        List<SectionDiagnostic> sectionDiagnostics,
        AnswerChangeMatrix changes)
    {
        int total = reviews.Count;
        int correct = reviews.Count(r => r.IsCorrect);
        int unanswered = reviews.Count(r => r.IsUnanswered);
        int incorrect = total - correct - unanswered;

        var correctItems = reviews.Where(r => r.IsCorrect).ToList();
        var missedItems = reviews.Where(r => !r.IsCorrect).ToList();
        var flaggedItems = reviews.Where(r => r.IsFlagged).ToList();

        var quantItems = reviews.Where(r => string.Equals(r.Question.Domain, "كمي", StringComparison.OrdinalIgnoreCase)).ToList();
        var verbalItems = reviews.Where(r => string.Equals(r.Question.Domain, "لفظي", StringComparison.OrdinalIgnoreCase)).ToList();

        var subSkillDiagnostics = reviews
            .GroupBy(r => (r.Question.Domain, r.Question.SubSkill))
            .OrderBy(g => g.Key.Domain)
            .ThenBy(g => g.Key.SubSkill)
            .Select(g => new SubSkillDiagnostic
            {
                Domain = g.Key.Domain,
                SubSkill = g.Key.SubSkill,
                TotalQuestions = g.Count(),
                CorrectCount = g.Count(r => r.IsCorrect),
                AverageTimeSeconds = Math.Round(g.Average(r => r.TimeSpentSeconds), 1)
            })
            .ToList();

        return new ExamDiagnosticReport
        {
            SessionId = session.Id,
            BlueprintName = blueprintName,
            ExamineeName = session.ExamineeName,
            Mode = session.Mode,
            StartedAt = session.StartedAt,
            CompletedAt = session.CompletedAt ?? DateTime.UtcNow,
            TotalQuestions = total,
            CorrectCount = correct,
            IncorrectCount = incorrect,
            UnansweredCount = unanswered,
            OverallScaledScore = ComputeQiyasScaledScore(reviews),
            QuantitativeScaledScore = quantItems.Count > 0 ? ComputeQiyasScaledScore(quantItems) : null,
            VerbalScaledScore = verbalItems.Count > 0 ? ComputeQiyasScaledScore(verbalItems) : null,
            AverageTimePerQuestionSeconds = total > 0 ? Math.Round(reviews.Average(r => r.TimeSpentSeconds), 1) : 0,
            AverageTimeOnCorrectSeconds = correctItems.Count > 0 ? Math.Round(correctItems.Average(r => r.TimeSpentSeconds), 1) : 0,
            AverageTimeOnMissedSeconds = missedItems.Count > 0 ? Math.Round(missedItems.Average(r => r.TimeSpentSeconds), 1) : 0,
            FlaggedTotal = flaggedItems.Count,
            FlaggedCorrect = flaggedItems.Count(r => r.IsCorrect),
            AnswerChanges = changes,
            SectionBreakdowns = sectionDiagnostics,
            SubSkillBreakdowns = subSkillDiagnostics,
            QuestionReviews = reviews
        };
    }

    /// <summary>
    /// Computes an estimated Qiyas scaled score (0..100) blending accuracy with IRT difficulty weighting
    /// modeled around Qiyas's empirical mean (~65) and spread.
    /// </summary>
    private static double ComputeQiyasScaledScore(List<QuestionReviewDetail> items)
    {
        if (items.Count == 0) return 0;

        double weightedCorrect = 0;
        double weightedMax = 0;

        foreach (var item in items)
        {
            double difficultyWeight = 0.85 + (item.Question.DifficultyTier * 0.08);
            weightedMax += difficultyWeight;
            if (item.IsCorrect)
                weightedCorrect += difficultyWeight;
        }

        double rawRatio = weightedMax > 0 ? weightedCorrect / weightedMax : 0;
        // Blend direct accuracy with slight psychometric scaling curve bounded strictly in [0, 100]
        double scaled = rawRatio <= 0
            ? 0
            : Math.Min(100.0, Math.Max(0.0, (rawRatio * 88.0) + (Math.Sqrt(rawRatio) * 12.0)));

        return Math.Round(scaled, 1);
    }
}
