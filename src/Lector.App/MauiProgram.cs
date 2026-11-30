using Lector.App.Speech;
using Lector.App.ViewModels;
using Lector.App.Views;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Core.TextProcessing;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;

#if ANDROID
using Android.App;
#endif

namespace Lector.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddSingleton(TextToSpeech.Default);

        // Adaptadores nativos: producen audio local con búfer y salida con posición.
        // La rama por plataforma evita registrar tipos WINRT en Android y viceversa.
#if WINDOWS
        builder.Services.AddSingleton<IPlatformAudioSynthesizer, WindowsSpeechSynthesizer>();
        builder.Services.AddSingleton<IAudioOutput, WindowsAudioOutput>();
#elif ANDROID
        builder.Services.AddSingleton<IPlatformAudioSynthesizer>(_ =>
            new AndroidSpeechSynthesizer(Application.Context));
        builder.Services.AddSingleton<IAudioOutput>(sp =>
            new AndroidAudioOutput(sp.GetRequiredService<IPlatformAudioSynthesizer>()));
#endif

        // Factoría explícita: el adaptador nativo es opcional y la resolución directa
        // por tipo con parámetros opcionales no está garantizada por todos los contenedores.
        builder.Services.AddSingleton<ISpeechEngine>(sp =>
            new MauiSpeechEngine(sp.GetRequiredService<ITextToSpeech>(),
                sp.GetService<IPlatformAudioSynthesizer>()));
#if WINDOWS || ANDROID
        builder.Services.AddSingleton<ISpeechPlaybackEngine, SpeechPlaybackEngine>();
#else
        builder.Services.AddSingleton<ISpeechPlaybackEngine, DirectSpeechPlaybackEngine>();
#endif

        builder.Services.AddSingleton<ITextProcessor, TextProcessor>();
        builder.Services.AddSingleton<ICodeReadingEngine, CodeReadingEngine>();
        builder.Services.AddSingleton(_ => new LocalStore(Path.Combine(FileSystem.AppDataDirectory, "lector.db")));
        builder.Services.AddSingleton<IPreferencesStore, PreferencesStoreAdapter>();
        builder.Services.AddSingleton<IDocumentImportService, DocumentImportAdapter>();

        // El gestor de voces recibe los motores compatibles en el momento de crearse.
        // 'EnsureHasEngines' falla en el arranque si no hay ninguno: VoiceManager nunca
        // queda mudo sin que la aplicación lo sepa.
        builder.Services.AddSingleton(sp => new VoiceManager(sp.GetRequiredService<LocalStore>()));
        builder.Services.AddSingleton<IVoiceCatalog>(sp =>
        {
            var manager = sp.GetRequiredService<VoiceManager>();
            var catalog = new VoiceCatalogAdapter(manager);
            var engine = sp.GetService<ISpeechEngine>();
            catalog.RegisterEngines(engine is null
                ? Array.Empty<ISpeechEngine>()
                : new[] { engine });
            catalog.EnsureHasEngines();
            return catalog;
        });
        builder.Services.AddSingleton<ReadingCoordinator>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
