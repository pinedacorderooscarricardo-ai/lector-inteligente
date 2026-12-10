using Lector.App.Speech;
using Lector.App.ViewModels;
using Lector.App.Views;
using Lector.Core.Abstractions;
using Lector.Core.Speech;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Composition;
using Lector.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;

namespace Lector.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        builder.Services.AddSingleton(TextToSpeech.Default);

        // Propiedad de recursos: el contenedor es el único dueño de los singletons de
        // voz/audio; los motores no liberan sus dependencias inyectadas. Como esos
        // servicios solo implementan IAsyncDisposable, el host debe cerrar con
        // MauiApp.DisposeAsync (el Dispose síncrono lanzaría).

        // Adaptadores nativos: producen audio local con búfer y salida con posición.
        // La rama por plataforma evita registrar tipos WINRT en Android y viceversa.
#if WINDOWS
        builder.Services.AddSingleton<IPlatformAudioSynthesizer, WindowsSpeechSynthesizer>();
        builder.Services.AddSingleton<IAudioOutput, WindowsAudioOutput>();
#elif ANDROID
        builder.Services.AddSingleton<IPlatformAudioSynthesizer>(_ =>
            new AndroidSpeechSynthesizer(Android.App.Application.Context));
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

        builder.Services.AddSingleton(_ => new LocalStore(Path.Combine(FileSystem.AppDataDirectory, "lector.db")));
        builder.Services.AddSingleton<IPreferencesStore, PreferencesStoreAdapter>();
        builder.Services.AddSingleton<IDocumentImportService, DocumentImportAdapter>();

        // El gestor de voces recibe los motores compatibles en el momento de crearse.
        // 'EnsureHasEngines' falla en el arranque si no hay ninguno: VoiceManager nunca
        // queda mudo sin que la aplicación lo sepa.
        builder.Services.AddSingleton(sp =>
            LectorComposition.CreateVoiceCatalog(sp.GetRequiredService<LocalStore>(),
                sp.GetService<ISpeechEngine>()));
        // Una sola instancia del adaptador para catálogo y perfiles: comparten el
        // mismo VoiceManager y su estado de verificación.
        builder.Services.AddSingleton<IVoiceCatalog>(sp => sp.GetRequiredService<VoiceCatalogAdapter>());
        builder.Services.AddSingleton<IVoiceProfileStore>(sp => sp.GetRequiredService<VoiceCatalogAdapter>());
        builder.Services.AddSingleton(sp =>
            LectorComposition.CreateReadingCoordinator(sp.GetRequiredService<ISpeechPlaybackEngine>()));
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();
        builder.Services.AddSingleton<AppShell>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
