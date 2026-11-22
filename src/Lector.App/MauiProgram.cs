using Lector.App.Speech;
using Lector.App.ViewModels;
using Lector.App.Views;
using Lector.Core.Abstractions;
using Lector.Core.CodeAnalysis;
using Lector.Core.Reading;
using Lector.Core.Speech;
using Lector.Core.TextProcessing;
using Lector.Infrastructure.Storage;
using Lector.Infrastructure.Voice;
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
        builder.Services.AddSingleton<IAudioOutput, AndroidAudioOutput>();
#endif

        builder.Services.AddSingleton<ISpeechEngine, MauiSpeechEngine>();
#if WINDOWS || ANDROID
        builder.Services.AddSingleton<ISpeechPlaybackEngine, SpeechPlaybackEngine>();
#else
        builder.Services.AddSingleton<ISpeechPlaybackEngine, DirectSpeechPlaybackEngine>();
#endif

        builder.Services.AddSingleton<ITextProcessor, TextProcessor>();
        builder.Services.AddSingleton<ICodeReadingEngine, CodeReadingEngine>();
        builder.Services.AddSingleton(_ => new LocalStore(Path.Combine(FileSystem.AppDataDirectory, "lector.db")));
        builder.Services.AddSingleton<VoiceManager>();
        builder.Services.AddSingleton<ReadingCoordinator>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
