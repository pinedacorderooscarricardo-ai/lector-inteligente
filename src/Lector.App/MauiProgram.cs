using Lector.App.Platform;
using Lector.App.Speech;
using Lector.App.Views;
using Lector.Core.Abstractions;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Infrastructure.Adapters;
using Lector.Infrastructure.Composition;
using Lector.Infrastructure.Diagnostics;
using Lector.Infrastructure.Storage;
using Lector.Presentation.Platform;
using Lector.Presentation.ViewModels;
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
        // Una sola coordinación por motor para el reproductor y el catálogo: las
        // voces no se prueban ni cambian mientras una lectura usa el sintetizador.
        builder.Services.AddSingleton<ISpeechEngineCoordinator, SpeechEngineCoordinator>();
#if WINDOWS || ANDROID
        builder.Services.AddSingleton<ISpeechPlaybackEngine>(sp =>
            new SpeechPlaybackEngine(
                sp.GetRequiredService<ISpeechEngine>(),
                sp.GetRequiredService<IAudioOutput>(),
                coordinator: sp.GetRequiredService<ISpeechEngineCoordinator>(),
                diagnostics: sp.GetService<IDiagnosticsSink>()));
#else
        builder.Services.AddSingleton<ISpeechPlaybackEngine>(sp =>
            new DirectSpeechPlaybackEngine(
                sp.GetRequiredService<ISpeechEngine>(),
                coordinator: sp.GetRequiredService<ISpeechEngineCoordinator>(),
                diagnostics: sp.GetService<IDiagnosticsSink>()));
#endif

        // Rutas del almacén en la carpeta privada de la app. Se calculan al
        // resolver (no al construir el contenedor) porque FileSystem depende de
        // la plataforma ya inicializada.
        static string DataPath(string fileName) =>
            Path.Combine(FileSystem.AppDataDirectory, fileName);

        static bool LocalDiagnosticsEnabled()
        {
            try
            {
                return string.Equals(
                           Environment.GetEnvironmentVariable("LECTOR_DIAGNOSTICS"),
                           "1", StringComparison.Ordinal) ||
                       File.Exists(DataPath("diagnostics.enabled"));
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Diagnóstico del núcleo e infraestructura hacia el ILogger del host y,
        // solo si se activa por configuración o consentimiento, a un archivo local
        // privado, limitado y sin contenido de documentos ni claves.
        builder.Services.AddSingleton<IDiagnosticsSink>(sp =>
            new MauiDiagnosticsSink(sp.GetService<ILoggerFactory>(),
                new LocalFileDiagnosticsSink(DataPath("diagnostics"), LocalDiagnosticsEnabled())));

        // Clave del almacén cifrado: Keystore en Android y DPAPI del usuario en Windows.
        // Nunca se guarda junto a la base de datos en claro.
#if ANDROID
        builder.Services.AddSingleton<IStorageKeyProvider>(_ => new SecureStorageKeyProvider());
#elif WINDOWS
        builder.Services.AddSingleton<IStorageKeyProvider>(_ =>
            new DpapiStorageKeyProvider(DataPath("lector.key")));
#endif
        builder.Services.AddSingleton(sp => new LocalStore(
            DataPath("lector.db"), sp.GetService<IDiagnosticsSink>(),
            sp.GetService<IStorageKeyProvider>()));
        // Aparta la base incompatible sin borrarla cuando la clave no coincide
        // (p. ej. se perdió lector.key y se generó otra): la app muestra entonces
        // una pantalla de recuperación en lugar de fallar en cada arranque.
        builder.Services.AddSingleton<IStorageRecovery>(sp =>
            new LocalStoreRecovery(DataPath("lector.db"), sp.GetService<IDiagnosticsSink>()));
        builder.Services.AddSingleton<IPreferencesStore, PreferencesStoreAdapter>();
        // App resuelve las preferencias de forma diferida (no en su constructor)
        // para poder capturar el fallo de clave y mostrar la pantalla de recuperación.
        builder.Services.AddSingleton<Func<IPreferencesStore>>(sp =>
            () => sp.GetRequiredService<IPreferencesStore>());
        builder.Services.AddSingleton<IReadingHistoryStore>(
            sp => new ReadingHistoryAdapter(sp.GetRequiredService<LocalStore>()));
        builder.Services.AddSingleton<IDocumentImportService>(sp =>
            new DocumentImportAdapter(sp.GetService<IDiagnosticsSink>()));

        // El gestor de voces recibe los motores compatibles en el momento de crearse.
        // 'EnsureHasEngines' falla en el arranque si no hay ninguno: VoiceManager nunca
        // queda mudo sin que la aplicación lo sepa.
        builder.Services.AddSingleton(sp =>
            LectorComposition.CreateVoiceCatalog(sp.GetRequiredService<LocalStore>(),
                sp.GetService<ISpeechEngine>(),
                sp.GetRequiredService<ISpeechEngineCoordinator>(),
                sp.GetService<IDiagnosticsSink>()));
        // Una sola instancia del adaptador para catálogo y perfiles: comparten el
        // mismo VoiceManager y su estado de verificación.
        builder.Services.AddSingleton<IVoiceCatalog>(sp => sp.GetRequiredService<VoiceCatalogAdapter>());
        builder.Services.AddSingleton<IVoiceProfileStore>(sp => sp.GetRequiredService<VoiceCatalogAdapter>());
        builder.Services.AddSingleton(sp =>
            LectorComposition.CreateReadingCoordinator(sp.GetRequiredService<ISpeechPlaybackEngine>()));

        // Servicios de plataforma que la presentación consume por contrato: la capa
        // net10.0 no referencia MAUI y las pruebas pueden sustituirlos.
        builder.Services.AddSingleton<IClipboardService, MauiClipboardService>();
        // El selector conserva las copias que el historial puede reabrir.
        builder.Services.AddSingleton<IFilePickerService>(sp =>
            new MauiFilePickerService(sp.GetService<IReadingHistoryStore>()));
        builder.Services.AddSingleton<IUiDispatcher, MauiUiDispatcher>();

        // Factoría explícita: los delegados de plataforma no se resuelven por tipo
        // en todos los contenedores y aquí deben llegar siempre las implementaciones reales.
        builder.Services.AddSingleton(sp => new MainViewModel(
            sp.GetRequiredService<ReadingCoordinator>(),
            sp.GetRequiredService<ISpeechPlaybackEngine>(),
            sp.GetRequiredService<IVoiceCatalog>(),
            sp.GetRequiredService<IPreferencesStore>(),
            sp.GetRequiredService<IDocumentImportService>(),
            sp.GetRequiredService<IVoiceProfileStore>(),
            clipboard: sp.GetRequiredService<IClipboardService>(),
            filePicker: sp.GetRequiredService<IFilePickerService>(),
            uiDispatcher: sp.GetRequiredService<IUiDispatcher>(),
            history: sp.GetRequiredService<IReadingHistoryStore>()));
        // Páginas y Shell por ventana: al recrear la Activity (Android) o abrir
        // otra ventana, los visuales no pueden reutilizar el handler anterior.
        // El estado compartido vive en los ViewModel y servicios (singletons).
        builder.Services.AddTransient<MainPage>();
        builder.Services.AddTransient<VoicesPage>();
        builder.Services.AddTransient<CodeModePage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<HistoryPage>();
        builder.Services.AddTransient<AppShell>();
        // Dependencia explícita y diferida: App no resuelve servicios del contenedor,
        // solo pide el shell cuando la ventana ya existe y los recursos están cargados.
        builder.Services.AddSingleton<Func<AppShell>>(sp => () => sp.GetRequiredService<AppShell>());

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
