using System.Text.Json;
using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Core.Engine;

public sealed class ExamAssembler
{
    private readonly IQuestionBankRepository _questionBank;
    private readonly MstRouter _mstRouter;

    public ExamAssembler(IQuestionBankRepository questionBank, MstRouter mstRouter)
    {
        _questionBank = questionBank;
        _mstRouter = mstRouter;
    }

    public async Task<List<RuntimeQuestionState>> AssembleSectionAsync(
        BlueprintSection section,
        HashSet<long> alreadyUsedQuestionIds,
        MstPerformanceBand? mstBand = null,
        int? overrideQuestionCount = null,
        string? sourceFilter = null,
        CancellationToken ct = default)
    {
        int targetCount = Math.Max(1, overrideQuestionCount ?? section.QuestionCount);
        var allQuestions = await _questionBank.GetAllQuestionsAsync(ct: ct);
        if (!string.IsNullOrWhiteSpace(sourceFilter))
        {
            allQuestions = allQuestions
                .Where(q => string.Equals(q.SourcePdfName, sourceFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        var recentlyAttempted = await _questionBank.GetRecentlyAttemptedQuestionIdsAsync(3, ct);

        DomainFilterSpec filter = ParseFilter(section.DomainFilterJson);

        // 1. Filter candidates by section type and domain spec
        var candidates = allQuestions
            .Where(q => !alreadyUsedQuestionIds.Contains(q.Id))
            .Where(q => MatchesSection(q, section, filter))
            .ToList();

        // If bank has fewer unused items than requested, allow reuse of items matching section
        if (candidates.Count < targetCount)
        {
            var matchingAll = allQuestions
                .Where(q => MatchesSection(q, section, filter))
                .Where(q => candidates.All(c => c.Id != q.Id))
                .ToList();
            candidates.AddRange(matchingAll);
        }

        if (candidates.Count == 0)
            return new List<RuntimeQuestionState>();

        // 2. Partition into contiguous stimulus blocks vs. standalone items
        var stimulusGroups = candidates
            .Where(q => q.StimulusId.HasValue)
            .GroupBy(q => q.StimulusId!.Value)
            .Select(g => g.OrderBy(q => q.Id).ToList())
            .ToList();

        var standaloneItems = candidates
            .Where(q => !q.StimulusId.HasValue)
            .ToList();

        // 3. Score candidates for stratified selection (deprioritize recently attempted, match MST band)
        double targetDifficulty = mstBand.HasValue ? _mstRouter.GetTargetDifficultyTier(mstBand.Value) : 3.0;
        var preferredTiers = mstBand.HasValue ? _mstRouter.GetPreferredDifficultyTiers(mstBand.Value) : [1, 2, 3, 4, 5];

        var selected = new List<Question>();
        var selectedIds = new HashSet<long>();

        // Listening sections MUST pull audio stimulus blocks first
        if (section.SectionType == SectionType.Listening || filter.IncludeStimulusGroups)
        {
            var orderedGroups = stimulusGroups
                .OrderBy(g => g.Any(q => recentlyAttempted.Contains(q.Id)) ? 1 : 0)
                .ThenBy(g => Math.Abs(g.Average(q => q.DifficultyTier) - targetDifficulty))
                .ToList();

            foreach (var group in orderedGroups)
            {
                if (selected.Count + group.Count <= targetCount)
                {
                    // For non-listening sections, don't let stimulus groups swallow 100% if standalone items exist
                    if (section.SectionType != SectionType.Listening &&
                        standaloneItems.Count > 0 &&
                        selected.Count > 0 &&
                        selected.Count + group.Count > Math.Ceiling(targetCount * 0.6))
                    {
                        continue;
                    }

                    foreach (var q in group)
                    {
                        if (selectedIds.Add(q.Id))
                            selected.Add(q);
                    }
                }
            }
        }

        // 4. Honor explicit sub-skill quotas if provided
        if (filter.SubSkillQuotas is { Count: > 0 })
        {
            foreach (var (subSkill, quota) in filter.SubSkillQuotas)
            {
                int currentInSubSkill = selected.Count(q =>
                    string.Equals(q.SubSkill, subSkill, StringComparison.OrdinalIgnoreCase));
                int needed = Math.Min(quota - currentInSubSkill, targetCount - selected.Count);
                if (needed <= 0) continue;

                var pool = RankItems(
                    standaloneItems.Where(q =>
                        !selectedIds.Contains(q.Id) &&
                        string.Equals(q.SubSkill, subSkill, StringComparison.OrdinalIgnoreCase)),
                    recentlyAttempted,
                    preferredTiers,
                    targetDifficulty);

                foreach (var q in pool.Take(needed))
                {
                    if (selectedIds.Add(q.Id))
                        selected.Add(q);
                }
            }
        }

        // 5. Fill remaining slots with stratified difficulty balancing across sub-skills
        int remaining = targetCount - selected.Count;
        if (remaining > 0)
        {
            var remainingPool = standaloneItems
                .Where(q => !selectedIds.Contains(q.Id))
                .ToList();

            // Round-robin across difficulty tiers / sub-skills while respecting MST preference
            var tierBuckets = preferredTiers
                .Select(tier => RankItems(
                    remainingPool.Where(q => q.DifficultyTier == tier),
                    recentlyAttempted,
                    preferredTiers,
                    targetDifficulty).ToList())
                .Where(b => b.Count > 0)
                .ToList();

            bool progressed = true;
            while (selected.Count < targetCount && progressed)
            {
                progressed = false;
                foreach (var bucket in tierBuckets)
                {
                    if (selected.Count >= targetCount) break;
                    var next = bucket.FirstOrDefault(q => !selectedIds.Contains(q.Id));
                    if (next is not null)
                    {
                        selectedIds.Add(next.Id);
                        selected.Add(next);
                        progressed = true;
                    }
                }
            }

            // Fallback: any remaining candidates (including other difficulty tiers or leftover stimulus items)
            if (selected.Count < targetCount)
            {
                var fallback = RankItems(
                    candidates.Where(q => !selectedIds.Contains(q.Id)),
                    recentlyAttempted,
                    preferredTiers,
                    targetDifficulty);

                foreach (var q in fallback)
                {
                    if (selected.Count >= targetCount) break;
                    if (selectedIds.Add(q.Id))
                        selected.Add(q);
                }
            }
        }

        // 6. Keep stimulus-linked items contiguous in final delivery order
        var orderedFinal = OrderContiguously(selected);

        foreach (var q in orderedFinal)
            alreadyUsedQuestionIds.Add(q.Id);

        var states = new List<RuntimeQuestionState>(orderedFinal.Count);
        for (int i = 0; i < orderedFinal.Count; i++)
        {
            states.Add(new RuntimeQuestionState
            {
                Question = orderedFinal[i],
                SectionOrder = section.SectionOrder,
                QuestionOrder = i + 1
            });
        }

        return states;
    }

    private static List<Question> OrderContiguously(List<Question> items)
    {
        var result = new List<Question>(items.Count);
        var placedStimuli = new HashSet<long>();

        foreach (var item in items)
        {
            if (item.StimulusId is long stimId)
            {
                if (!placedStimuli.Add(stimId))
                    continue;
                result.AddRange(items.Where(q => q.StimulusId == stimId));
            }
            else
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static IEnumerable<Question> RankItems(
        IEnumerable<Question> items,
        HashSet<long> recentlyAttempted,
        int[] preferredTiers,
        double targetDifficulty)
    {
        var preferredSet = new HashSet<int>(preferredTiers);
        return items
            .OrderBy(q => recentlyAttempted.Contains(q.Id) ? 1 : 0)
            .ThenBy(q => preferredSet.Contains(q.DifficultyTier) ? 0 : 1)
            .ThenBy(q => Math.Abs(q.DifficultyTier - targetDifficulty))
            .ThenBy(q => q.Id);
    }

    private static bool MatchesSection(Question q, BlueprintSection section, DomainFilterSpec filter)
    {
        if (section.SectionType == SectionType.Listening)
        {
            return q.Stimulus?.Type == StimulusType.AudioClip ||
                   string.Equals(q.Domain, "استماع", StringComparison.OrdinalIgnoreCase);
        }

        // Exclude listening-only items from non-listening sections
        if (q.Stimulus?.Type == StimulusType.AudioClip ||
            string.Equals(q.Domain, "استماع", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (filter.Domains is { Count: > 0 })
        {
            if (!filter.Domains.Any(d => string.Equals(d, q.Domain, StringComparison.OrdinalIgnoreCase)))
                return false;
        }
        else if (section.SectionType == SectionType.Quantitative)
        {
            if (!string.Equals(q.Domain, "كمي", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        else if (section.SectionType == SectionType.Verbal)
        {
            if (!string.Equals(q.Domain, "لفظي", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (filter.DifficultyTiers is { Count: > 0 } && !filter.DifficultyTiers.Contains(q.DifficultyTier))
            return false;

        return true;
    }

    private static DomainFilterSpec ParseFilter(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new DomainFilterSpec();

        try
        {
            return JsonSerializer.Deserialize<DomainFilterSpec>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new DomainFilterSpec();
        }
        catch
        {
            return new DomainFilterSpec();
        }
    }
}
