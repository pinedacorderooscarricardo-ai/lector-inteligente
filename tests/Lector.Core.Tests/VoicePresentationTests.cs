using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// La lógica de presentación de voces vive en Shared para poder probarla sin MAUI.
/// </summary>
public class VoicePresentationTests
{
    [Fact]
    public void KeyOf_CombinesEngineAndVoiceId()
    {
        var voice = Voice("motor", "voz");

        Assert.Equal("motor:voz", VoicePresentation.KeyOf(voice));
    }

    [Fact]
    public void LabelOf_MarksOnlyVerifiedOfflineVoicesAsLocal()
    {
        var verified = Voice("motor", "voz", VoiceAvailabilityState.VerifiedOffline);
        var installed = Voice("motor", "voz", VoiceAvailabilityState.Installed);

        Assert.EndsWith(" · local", VoicePresentation.LabelOf(verified), StringComparison.Ordinal);
        Assert.DoesNotContain(" · local", VoicePresentation.LabelOf(installed), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(VoiceAvailabilityState.VerifiedOffline, "verificada offline")]
    [InlineData(VoiceAvailabilityState.Installed, "instalada (sin verificar)")]
    [InlineData(VoiceAvailabilityState.RequiresInternet, "requiere conexión")]
    [InlineData(VoiceAvailabilityState.VerificationFailed, "verificación fallida")]
    [InlineData(VoiceAvailabilityState.Unavailable, "no disponible")]
    [InlineData(VoiceAvailabilityState.Unknown, "estado indeterminado")]
    public void StateText_TranslatesEveryState(VoiceAvailabilityState state, string expected)
    {
        Assert.Equal(expected, VoicePresentation.StateText(state));
    }

    [Fact]
    public void BuildStatus_WhenReconciled_KeepsCurrentMessage()
    {
        var status = VoicePresentation.BuildStatus(
            Array.Empty<VoiceAvailability>(), Array.Empty<VoiceOption>(),
            restored: false, currentStatus: "mensaje previo", reconciled: true);

        Assert.Equal("mensaje previo", status);
    }

    [Fact]
    public void BuildStatus_WithoutVoices_ExplainsTheReason()
    {
        Assert.Equal("No hay voces locales verificadas en este dispositivo.",
            VoicePresentation.BuildStatus(Array.Empty<VoiceAvailability>(),
                Array.Empty<VoiceOption>(), false, string.Empty, false));

        var online = new[] { Voice("motor", "voz", VoiceAvailabilityState.RequiresInternet) };
        Assert.Equal("Todas las voces requieren conexión; no hay alternativa local.",
            VoicePresentation.BuildStatus(online, Array.Empty<VoiceOption>(),
                false, string.Empty, false));

        var unverified = new[] { Voice("motor", "voz", VoiceAvailabilityState.Installed) };
        Assert.Equal("Ninguna voz superó la verificación local; no se puede garantizar uso sin Internet.",
            VoicePresentation.BuildStatus(unverified, Array.Empty<VoiceOption>(),
                false, string.Empty, false));
    }

    [Fact]
    public void BuildStatus_WithOptions_ReportsRestoredSelection()
    {
        var voice = Voice("motor", "voz");
        var options = new[] { Option(voice) };

        Assert.Equal("1 voz/voces disponibles.",
            VoicePresentation.BuildStatus(new[] { voice }, options,
                restored: true, string.Empty, reconciled: false));

        Assert.Equal("1 voz/voces disponibles. Se seleccionó la primera de forma automática.",
            VoicePresentation.BuildStatus(new[] { voice }, options,
                restored: false, string.Empty, reconciled: false));
    }

    private static VoiceAvailability Voice(string engineId, string voiceId,
        VoiceAvailabilityState state = VoiceAvailabilityState.Installed) =>
        new(new SpeechVoice(voiceId, "Voz", "es-ES", "Voz", IsOffline: true),
            engineId, IsAvailableOffline: state == VoiceAvailabilityState.VerifiedOffline,
            Platform: "Windows", State: state);

    private static VoiceOption Option(VoiceAvailability voice) =>
        new(VoicePresentation.KeyOf(voice), VoicePresentation.LabelOf(voice), voice);
}
