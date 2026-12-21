namespace QiyasSimulator.Core.Enums;

public enum ExamPhase
{
    Hub = 0,
    WelcomeAudioCheck = 1,
    MetadataVerification = 2,
    InSection = 3,
    PostExamSurvey = 4,
    ExamTermination = 5,
    Completed = 6
}

public enum ExamMode
{
    StrictHallSimulation = 0,
    GuidedPractice = 1
}

public enum ExamDomainFocus
{
    All = 0,
    VerbalOnly = 1,
    QuantitativeOnly = 2
}

public enum SectionType
{
    Standard = 0,
    Quantitative = 1,
    Verbal = 2,
    Listening = 3
}

public enum StimulusType
{
    None = 0,
    ReadingPassage = 1,
    AudioClip = 2,
    SharedGraph = 3
}

public enum SectionSubState
{
    ActiveQuestion = 0,
    SectionReview = 1
}

public enum ReviewFilterMode
{
    None = 0,
    ReviewAll = 1,
    ReviewIncomplete = 2,
    ReviewFlagged = 3
}

public enum MstPerformanceBand
{
    Low = 0,
    Medium = 1,
    High = 2
}
