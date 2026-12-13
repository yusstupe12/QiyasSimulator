using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QiyasSimulator.Core.Interfaces;

namespace QiyasSimulator.Studio.ViewModels;

public sealed partial class StudioMainViewModel : ObservableObject
{
    private readonly IQuestionBankRepository _questionRepo;
    private readonly IDataPathProvider _paths;

    public StudioMainViewModel(
        SourcingViewModel sourcing,
        BankManagerViewModel bankManager,
        BlueprintBuilderViewModel blueprintBuilder,
        IQuestionBankRepository questionRepo,
        IDataPathProvider paths)
    {
        Sourcing = sourcing;
        BankManager = bankManager;
        BlueprintBuilder = blueprintBuilder;
        _questionRepo = questionRepo;
        _paths = paths;

        Sourcing.DatabaseUpdated += async (_, _) => await RefreshHeaderStatsAsync();
        BankManager.DatabaseUpdated += async (_, _) => await RefreshHeaderStatsAsync();
        SharedDbPathDisplay = paths.DatabasePath;
    }

    public SourcingViewModel Sourcing { get; }
    public BankManagerViewModel BankManager { get; }
    public BlueprintBuilderViewModel BlueprintBuilder { get; }

    [ObservableProperty] private int _activeTabIndex;
    [ObservableProperty] private int _totalQuestionsInDb;
    [ObservableProperty] private string _sharedDbPathDisplay = string.Empty;

    public async Task InitializeAsync()
    {
        await RefreshHeaderStatsAsync();
        await BankManager.LoadAsync();
        await BlueprintBuilder.LoadAsync();
        _ = Sourcing.CheckVisionEngineCommand.ExecuteAsync(null);
    }

    private async Task RefreshHeaderStatsAsync()
    {
        TotalQuestionsInDb = await _questionRepo.GetQuestionCountAsync();
    }

    [RelayCommand]
    private async Task SelectTabAsync(string idxStr)
    {
        if (!int.TryParse(idxStr, out int idx)) return;
        ActiveTabIndex = idx;
        await RefreshHeaderStatsAsync();
        if (idx == 1) await BankManager.LoadAsync();
        if (idx == 2) await BlueprintBuilder.LoadAsync();
    }

    [RelayCommand]
    private void OpenSharedDataFolder()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = _paths.DataRootDirectory,
            UseShellExecute = true
        });
    }
}
