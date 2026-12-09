using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Core.Engine;

public sealed class MstRouter
{
    /// <summary>
    /// Evaluates preliminary section performance at an irreversible section-lock boundary
    /// to route the subsequent section to Low, Medium, or High difficulty bands.
    /// </summary>
    public MstPerformanceBand EvaluateSection(RuntimeSectionState completedSection)
    {
        if (completedSection.Questions.Count == 0)
            return MstPerformanceBand.Medium;

        double weightedScore = 0;
        double maxWeightedScore = 0;

        foreach (var item in completedSection.Questions)
        {
            double weight = 0.7 + (item.Question.DifficultyTier * 0.15);
            maxWeightedScore += weight;

            if (item.SelectedOptionLabel is not null &&
                string.Equals(item.SelectedOptionLabel, item.Question.CorrectOptionLabel, StringComparison.OrdinalIgnoreCase))
            {
                weightedScore += weight;
            }
        }

        double ratio = maxWeightedScore > 0 ? weightedScore / maxWeightedScore : 0.5;

        if (ratio >= 0.72)
            return MstPerformanceBand.High;
        if (ratio <= 0.42)
            return MstPerformanceBand.Low;

        return MstPerformanceBand.Medium;
    }

    public int[] GetPreferredDifficultyTiers(MstPerformanceBand band) => band switch
    {
        MstPerformanceBand.Low => [1, 2, 3],
        MstPerformanceBand.Medium => [2, 3, 4],
        MstPerformanceBand.High => [3, 4, 5],
        _ => [1, 2, 3, 4, 5]
    };

    public double GetTargetDifficultyTier(MstPerformanceBand band) => band switch
    {
        MstPerformanceBand.Low => 1.8,
        MstPerformanceBand.Medium => 3.0,
        MstPerformanceBand.High => 4.3,
        _ => 3.0
    };
}
