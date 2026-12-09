using System.IO.Compression;
using System.Text;
using System.Text.Json;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Ingestion.Services;

public sealed class QuestionPackService
{
    private readonly IQuestionBankRepository _questionRepo;
    private readonly IDataPathProvider _paths;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public QuestionPackService(IQuestionBankRepository questionRepo, IDataPathProvider paths)
    {
        _questionRepo = questionRepo;
        _paths = paths;
    }

    public async Task ExportAsync(string outputPath, IEnumerable<Question> questions, string packName = "حزمة أسئلة قياس", CancellationToken ct = default)
    {
        var qList = questions.ToList();
        var pack = new QuestionPack
        {
            PackName = packName,
            ExportedAtUtc = DateTime.UtcNow
        };

        var stimulusKeyMap = new Dictionary<long, string>();
        var assetFilesToBundle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in qList)
        {
            string? stimKey = null;
            if (q.Stimulus is not null)
            {
                if (!stimulusKeyMap.TryGetValue(q.Stimulus.Id, out stimKey))
                {
                    stimKey = $"stim_{q.Stimulus.Id}";
                    stimulusKeyMap[q.Stimulus.Id] = stimKey;

                    string? mediaFileName = null;
                    if (!string.IsNullOrWhiteSpace(q.Stimulus.MediaPath))
                    {
                        string full = _paths.ResolveAssetFullPath(q.Stimulus.MediaPath);
                        if (File.Exists(full))
                        {
                            mediaFileName = Path.GetFileName(full);
                            assetFilesToBundle[$"audio/{mediaFileName}"] = full;
                        }
                    }

                    pack.Stimuli.Add(new QuestionPackStimulus
                    {
                        Key = stimKey,
                        Type = q.Stimulus.Type,
                        Title = q.Stimulus.Title,
                        ContentArabic = q.Stimulus.ContentArabic,
                        MediaFileName = mediaFileName,
                        PreReadSeconds = q.Stimulus.PreReadSeconds
                    });
                }
            }

            string? diagFileName = null;
            if (!string.IsNullOrWhiteSpace(q.DiagramPath))
            {
                string full = _paths.ResolveAssetFullPath(q.DiagramPath);
                if (File.Exists(full))
                {
                    diagFileName = Path.GetFileName(full);
                    assetFilesToBundle[$"diagrams/{diagFileName}"] = full;
                }
            }

            pack.Questions.Add(new QuestionPackItem
            {
                StimulusKey = stimKey,
                Domain = q.Domain,
                SubSkill = q.SubSkill,
                DifficultyTier = q.DifficultyTier,
                IrtDifficultyB = q.IrtDifficultyB,
                InstructionHeader = q.InstructionHeader,
                InstructionText = q.InstructionText,
                StemText = q.StemText,
                DiagramFileName = diagFileName,
                CorrectOptionLabel = q.CorrectOptionLabel,
                ExplanationText = q.ExplanationText,
                SourcePdfName = q.SourcePdfName,
                Options = q.Options.OrderBy(o => o.OptionOrder).Select(o => new QuestionPackOption
                {
                    Label = o.Label,
                    OptionOrder = o.OptionOrder,
                    OptionText = o.OptionText
                }).ToList()
            });
        }

        string json = JsonSerializer.Serialize(pack, JsonOptions);

        if (outputPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            using var zip = ZipFile.Open(outputPath, ZipArchiveMode.Create);

            var manifestEntry = zip.CreateEntry("pack.json", CompressionLevel.Optimal);
            await using (var writer = new StreamWriter(manifestEntry.Open(), Encoding.UTF8))
            {
                await writer.WriteAsync(json);
            }

            foreach (var (entryPath, fullFile) in assetFilesToBundle)
            {
                zip.CreateEntryFromFile(fullFile, entryPath, CompressionLevel.Optimal);
            }
        }
        else
        {
            await File.WriteAllTextAsync(outputPath, json, Encoding.UTF8, ct);
        }
    }

    public async Task<int> ImportAsync(string inputPath, CancellationToken ct = default)
    {
        QuestionPack? pack;
        var extractedDiagrams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var extractedAudio = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (inputPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(inputPath);
            var manifest = zip.GetEntry("pack.json")
                ?? throw new InvalidDataException("ملف الحزمة المضغوطة لا يحتوي على pack.json.");

            using (var reader = new StreamReader(manifest.Open(), Encoding.UTF8))
            {
                string json = await reader.ReadToEndAsync(ct);
                pack = JsonSerializer.Deserialize<QuestionPack>(json, JsonOptions);
            }

            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.StartsWith("diagrams/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entry.Name))
                {
                    string target = Path.Combine(_paths.DiagramsDirectory, $"{Guid.NewGuid():N}_{entry.Name}");
                    entry.ExtractToFile(target, overwrite: true);
                    extractedDiagrams[entry.Name] = _paths.MakeRelativeAssetPath(target);
                }
                else if (entry.FullName.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(entry.Name))
                {
                    string target = Path.Combine(_paths.AudioDirectory, $"{Guid.NewGuid():N}_{entry.Name}");
                    entry.ExtractToFile(target, overwrite: true);
                    extractedAudio[entry.Name] = _paths.MakeRelativeAssetPath(target);
                }
            }
        }
        else
        {
            string json = await File.ReadAllTextAsync(inputPath, Encoding.UTF8, ct);
            pack = JsonSerializer.Deserialize<QuestionPack>(json, JsonOptions);
        }

        if (pack is null)
            return 0;

        var stimulusIdMap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var stimDto in pack.Stimuli)
        {
            string? mediaPath = stimDto.MediaFileName is not null && extractedAudio.TryGetValue(stimDto.MediaFileName, out var mp)
                ? mp
                : null;

            long id = await _questionRepo.SaveStimulusAsync(new Stimulus
            {
                Type = stimDto.Type,
                Title = stimDto.Title,
                ContentArabic = stimDto.ContentArabic,
                MediaPath = mediaPath,
                PreReadSeconds = stimDto.PreReadSeconds
            }, ct);
            stimulusIdMap[stimDto.Key] = id;
        }

        int importedCount = 0;
        foreach (var qDto in pack.Questions)
        {
            long? stimId = qDto.StimulusKey is not null && stimulusIdMap.TryGetValue(qDto.StimulusKey, out var sid)
                ? sid
                : null;

            string? diagPath = qDto.DiagramFileName is not null && extractedDiagrams.TryGetValue(qDto.DiagramFileName, out var dp)
                ? dp
                : null;

            var question = new Question
            {
                StimulusId = stimId,
                Domain = string.IsNullOrWhiteSpace(qDto.Domain) ? "كمي" : qDto.Domain,
                SubSkill = string.IsNullOrWhiteSpace(qDto.SubSkill) ? "عام" : qDto.SubSkill,
                DifficultyTier = Math.Clamp(qDto.DifficultyTier, 1, 5),
                IrtDifficultyB = qDto.IrtDifficultyB,
                InstructionHeader = string.IsNullOrWhiteSpace(qDto.InstructionHeader) ? "أسئلة الاختيار من متعدد" : qDto.InstructionHeader,
                InstructionText = qDto.InstructionText,
                StemText = qDto.StemText,
                DiagramPath = diagPath,
                CorrectOptionLabel = JsonLatexSanitizer.NormalizeArabicLabel(qDto.CorrectOptionLabel),
                ExplanationText = qDto.ExplanationText,
                SourcePdfName = qDto.SourcePdfName ?? Path.GetFileName(inputPath),
                CreatedAt = DateTime.UtcNow,
                Options = qDto.Options.OrderBy(o => o.OptionOrder).Select((o, idx) => new QuestionOption
                {
                    Label = JsonLatexSanitizer.NormalizeArabicLabel(o.Label),
                    OptionOrder = o.OptionOrder > 0 ? o.OptionOrder : idx + 1,
                    OptionText = o.OptionText
                }).ToList()
            };

            await _questionRepo.SaveQuestionAsync(question, ct);
            importedCount++;
        }

        return importedCount;
    }
}
