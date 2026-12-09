using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using QiyasSimulator.App.Services;
using QiyasSimulator.App.ViewModels;
using QiyasSimulator.App.Views;
using QiyasSimulator.Core.Engine;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Data;
using QiyasSimulator.Data.Repositories;
using QiyasSimulator.Data.Seeding;
using QiyasSimulator.Ingestion.Runtime;
using QiyasSimulator.Ingestion.Services;

namespace QiyasSimulator.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        try
        {
            var dbInit = _serviceProvider.GetRequiredService<DatabaseInitializer>();
            await dbInit.InitializeAsync();

            var seeder = _serviceProvider.GetRequiredService<SeedDataGenerator>();
            await seeder.SeedIfEmptyAsync();

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"تعذّر تشغيل محاكي قياس:\n{ex.Message}",
                "خطأ في التشغيل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Data & SQLite Layer
        services.AddSingleton<IDataPathProvider, DataPathProvider>();
        services.AddSingleton<SqliteConnectionFactory>();
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<IAppSettingsRepository, AppSettingsRepository>();
        services.AddSingleton<IQuestionBankRepository, QuestionBankRepository>();
        services.AddSingleton<IBlueprintRepository, BlueprintRepository>();
        services.AddSingleton<IExamSessionRepository, ExamSessionRepository>();
        services.AddSingleton<SampleAssetGenerator>();
        services.AddSingleton<SeedDataGenerator>();

        // Core Psychometric & State Machine Layer
        services.AddSingleton<MstRouter>();
        services.AddSingleton<TelemetryCalculator>();
        services.AddTransient<ExamAssembler>();
        services.AddScoped<ExamStateMachine>();

        // Ingestion Layer (with built-in zero-setup managed Gemma 4 E2B runtime)
        services.AddSingleton<HttpClient>(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(10) });
        services.AddSingleton<EmbeddedGemmaRuntime>();
        services.AddSingleton<PdfPageRasterizer>();
        services.AddSingleton<DiagramCropper>();
        services.AddSingleton<GemmaVlmClient>();
        services.AddSingleton<QuestionPackService>();

        // WPF Services & ViewModels (Single-Window Architecture)
        services.AddScoped<IAudioPlaybackService, AudioPlaybackService>();
        services.AddScoped<ExamKioskViewModel>();

        services.AddSingleton<ExamLauncherViewModel>();
        services.AddSingleton<ImporterViewModel>();
        services.AddSingleton<AnalyticsViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
