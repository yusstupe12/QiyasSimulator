using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Data;
using QiyasSimulator.Data.Repositories;
using QiyasSimulator.Data.Seeding;
using QiyasSimulator.Ingestion.Runtime;
using QiyasSimulator.Ingestion.Services;
using QiyasSimulator.Studio.ViewModels;
using QiyasSimulator.Studio.Views;

namespace QiyasSimulator.Studio;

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

            var mainWindow = _serviceProvider.GetRequiredService<StudioMainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"تعذّر تشغيل استوديو المصادر:\n{ex.Message}",
                "خطأ في التشغيل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Shared SQLite Data Layer (same %LOCALAPPDATA%\QiyasSimulator\Data\qiyas.db as QiyasSimulator.App)
        services.AddSingleton<IDataPathProvider, DataPathProvider>();
        services.AddSingleton<SqliteConnectionFactory>();
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<IQuestionBankRepository, QuestionBankRepository>();
        services.AddSingleton<IBlueprintRepository, BlueprintRepository>();
        services.AddSingleton<SampleAssetGenerator>();
        services.AddSingleton<SeedDataGenerator>();

        // Gemma 4 E2B & PDF/Image Ingestion Layer (with built-in zero-setup managed runtime)
        services.AddSingleton<HttpClient>(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(10) });
        services.AddSingleton<EmbeddedGemmaRuntime>();
        services.AddSingleton<PdfPageRasterizer>();
        services.AddSingleton<DiagramCropper>();
        services.AddSingleton<GemmaVlmClient>();
        services.AddSingleton<QuestionPackService>();

        // Studio ViewModels & Main Window
        services.AddSingleton<SourcingViewModel>();
        services.AddSingleton<BankManagerViewModel>();
        services.AddSingleton<BlueprintBuilderViewModel>();
        services.AddSingleton<StudioMainViewModel>();
        services.AddSingleton<StudioMainWindow>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
