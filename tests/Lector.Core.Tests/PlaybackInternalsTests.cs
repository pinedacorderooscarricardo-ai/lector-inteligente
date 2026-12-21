using Lector.Core.Abstractions;
using Lector.Core.Audio;
using Lector.Core.Speech;
using Xunit;

namespace Lector.Core.Tests;

/// <summary>
/// Pruebas directas de las piezas internas del motor que antes solo se cubrían de
/// forma indirecta: cursor de reproducción, registro de métricas y control de
/// prefetch adaptativo. Lógica pura, sin temporizadores reales ni E/S.
/// </summary>
public class PlaybackInternalsTests
{
    // ---------- PlaybackCursor ----------

    [Fact]
    public void Cursor_ResetSinFragmento_DejaPosicionCeroPeroConservaElTotal()
    {
        var cursor = new PlaybackCursor();

        cursor.Reset(totalFragments: 7);

        var snapshot = cursor.Take();
        Assert.Equal(0, snapshot.Current);
        Assert.Equal(7, snapshot.Total);
        Assert.Equal(string.Empty, snapshot.Text);
        Assert.Equal(0, snapshot.ParagraphIndex);
        Assert.Equal(0, snapshot.TotalParagraphs);
        Assert.Equal(0, snapshot.StartIndex);
        Assert.Equal(0, snapshot.Length);
    }

    [Fact]
    public void Cursor_ResetConFragmento_NaceEnElDestinoDelSalto()
    {
        var cursor = new PlaybackCursor();
        var destino = new TextSegment("destino", 42, 7, FragmentIndex: 3, FragmentCount: 10,
            ParagraphIndex: 2, ParagraphCount: 4);

        cursor.Reset(totalFragments: 10, first: destino);

        var snapshot = cursor.Take();
        Assert.Equal(3, snapshot.Current);
        Assert.Equal(10, snapshot.Total);
        Assert.Equal("destino", snapshot.Text);
        Assert.Equal(2, snapshot.ParagraphIndex);
        Assert.Equal(4, snapshot.TotalParagraphs);
        Assert.Equal(42, snapshot.StartIndex);
        Assert.Equal(7, snapshot.Length);
    }

    [Fact]
    public void Cursor_MoveToActualizaTodosLosCampos()
    {
        var cursor = new PlaybackCursor();
        cursor.Reset(5);

        cursor.MoveTo(new TextSegment("dos", 10, 3, FragmentIndex: 1, FragmentCount: 5,
            ParagraphIndex: 1, ParagraphCount: 2));

        var snapshot = cursor.Take();
        Assert.Equal(1, snapshot.Current);
        Assert.Equal("dos", snapshot.Text);
        Assert.Equal(1, snapshot.ParagraphIndex);
        Assert.Equal(2, snapshot.TotalParagraphs);
        Assert.Equal(10, snapshot.StartIndex);
        Assert.Equal(3, snapshot.Length);
    }

    [Fact]
    public void Cursor_SinMetadatosDeParrafo_CadaFragmentoEsSuPropioParrafo()
    {
        var cursor = new PlaybackCursor();
        cursor.Reset(4);
        cursor.MoveTo(new TextSegment("c", 4, 1, FragmentIndex: 2, FragmentCount: 4));

        var snapshot = cursor.Take();
        Assert.Equal(2, snapshot.ParagraphIndex);
        Assert.Equal(4, snapshot.TotalParagraphs);
    }

    [Fact]
    public void Cursor_PosicionDePausa_SeConservaHastaReiniciar()
    {
        var cursor = new PlaybackCursor();
        cursor.Reset(3);
        cursor.SetPausedPosition(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2));

        var (position, duration) = cursor.PausedPosition();
        Assert.Equal(TimeSpan.FromMilliseconds(250), position);
        Assert.Equal(TimeSpan.FromSeconds(2), duration);

        cursor.Reset(3);
        Assert.Equal((TimeSpan.Zero, TimeSpan.Zero), cursor.PausedPosition());
    }

    [Fact]
    public void Cursor_LaInstantaneaEsUnaCopiaYNoCambiaSola()
    {
        var cursor = new PlaybackCursor();
        cursor.Reset(2, new TextSegment("a", 0, 1, 0, 2, 0, 1));
        var antes = cursor.Take();

        cursor.MoveTo(new TextSegment("b", 1, 1, 1, 2, 0, 1));

        Assert.Equal("a", antes.Text);
        Assert.Equal(0, antes.Current);
        Assert.Equal("b", cursor.Take().Text);
    }

    // ---------- PlaybackMetricsRecorder ----------

    [Fact]
    public void Metrics_RegistraLaSesionYLosContadores()
    {
        var recorder = new PlaybackMetricsRecorder();
        recorder.StartSession(generation: 3, totalFragments: 10, prefetchTarget: 2);
        recorder.RecordSynthesis(TimeSpan.FromMilliseconds(120), prefetchTarget: 3);
        recorder.RecordSynthesis(TimeSpan.FromMilliseconds(80), prefetchTarget: 4);
        recorder.RecordSkippedSynthesis();
        recorder.RecordPlayed();
        recorder.RecordPlayed();
        recorder.RecordPrefetchPeak(2);
        recorder.RecordPrefetchPeak(5);
        recorder.RecordPrefetchPeak(1);
        recorder.RecordPlayback(TimeSpan.FromMilliseconds(200), activeStreams: 2);
        recorder.RecordPlayback(TimeSpan.FromMilliseconds(100), activeStreams: 4);
        recorder.RecordStopResponse(TimeSpan.FromMilliseconds(15), prefetchTarget: 5);

        var metrics = recorder.Snapshot();
        Assert.Equal(3, metrics.Generation);
        Assert.Equal(10, metrics.TotalFragments);
        Assert.Equal(2, metrics.SynthesizedFragments);
        Assert.Equal(TimeSpan.FromMilliseconds(200), metrics.TotalSynthesisTime);
        Assert.Equal(1, metrics.SkippedFragments);
        Assert.Equal(2, metrics.PlayedFragments);
        Assert.Equal(5, metrics.PrefetchPeak);
        Assert.Equal(TimeSpan.FromMilliseconds(300), metrics.TotalPlaybackTime);
        Assert.Equal(4, metrics.ActiveAudioStreamsPeak);
        Assert.Equal(TimeSpan.FromMilliseconds(15), metrics.StopResponseTime);
        Assert.Equal(5, metrics.AdaptivePrefetchTarget);
        Assert.True(recorder.SessionElapsed >= TimeSpan.Zero);
    }

    [Fact]
    public void Metrics_LaInstantaneaNoExponeElObjetoMutable()
    {
        var recorder = new PlaybackMetricsRecorder();
        recorder.StartSession(1, 2, 1);
        recorder.RecordPlayed();

        var snapshot = recorder.Snapshot();
        snapshot.PlayedFragments = 99;

        Assert.Equal(1, recorder.Snapshot().PlayedFragments);
    }

    [Fact]
    public void Metrics_ComparaFormatosYSoloAceptaElPrimero()
    {
        var recorder = new PlaybackMetricsRecorder();
        var wav = new WavFormatInfo(1, 8000, 16, 1);

        Assert.False(recorder.TryAcceptFormat(wav));
        Assert.False(recorder.TryAcceptFormat(wav));
        Assert.True(recorder.TryAcceptFormat(new WavFormatInfo(2, 44100, 16, 1)));

        recorder.RecordFormatMismatch();
        recorder.RecordFormatMismatch();
        Assert.Equal(2, recorder.Snapshot().FormatMismatches);
    }

    [Fact]
    public void Metrics_PrimerFragmentoSoloSeRegistraUnaVez()
    {
        var recorder = new PlaybackMetricsRecorder();
        recorder.StartSession(1, 1, 1);

        recorder.RecordFirstFragment(TimeSpan.FromMilliseconds(50));
        recorder.RecordFirstFragment(TimeSpan.FromMilliseconds(500));

        Assert.Equal(TimeSpan.FromMilliseconds(50), recorder.Snapshot().TimeToFirstFragment);
    }

    [Fact]
    public void Metrics_IntervalosEntreFragmentos_CalculaMediaYMaximoYDescartaNegativos()
    {
        var recorder = new PlaybackMetricsRecorder();
        recorder.StartSession(1, 3, 1);
        recorder.RecordInterFragmentGap(TimeSpan.FromMilliseconds(10));
        recorder.RecordInterFragmentGap(TimeSpan.FromMilliseconds(30));
        recorder.RecordInterFragmentGap(TimeSpan.FromMilliseconds(-5));

        recorder.CompleteSession(prefetchTarget: 2);

        var metrics = recorder.Snapshot();
        Assert.Equal(TimeSpan.FromMilliseconds(30), metrics.MaxInterFragmentGap);
        // Un intervalo negativo es ruido de medición: se acota a cero, pero
        // sigue contando como intervalo (tres muestras: 10 + 30 + 0 = 40 ms).
        Assert.Equal(TimeSpan.FromTicks(TimeSpan.FromMilliseconds(40).Ticks / 3),
            metrics.AverageInterFragmentGap);
        Assert.Equal(2, metrics.AdaptivePrefetchTarget);
    }

    [Fact]
    public void Metrics_SinIntervalos_LaMediaEsCero()
    {
        var recorder = new PlaybackMetricsRecorder();
        recorder.StartSession(1, 0, 1);
        recorder.CompleteSession(1);

        Assert.Equal(TimeSpan.Zero, recorder.Snapshot().AverageInterFragmentGap);
    }

    // ---------- AdaptivePrefetchController ----------

    [Fact]
    public void Prefetch_ValidaYAcotaLaConfiguracion()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptivePrefetchController(2, minTarget: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdaptivePrefetchController(2, 4, 3));

        var alto = new AdaptivePrefetchController(99, 1, 8);
        Assert.Equal(8, alto.Target);
        Assert.Equal(8, alto.InitialTarget);
        Assert.Equal(1, alto.MinTarget);
        Assert.Equal(8, alto.MaxTarget);

        Assert.Equal(1, new AdaptivePrefetchController(-3, 1, 8).Target);
    }

    [Fact]
    public async Task Prefetch_HayCapacidad_NoEspera()
    {
        var controller = new AdaptivePrefetchController(2, 1, 8);

        await controller.WaitForCapacityAsync(() => 1, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Prefetch_ConsumoDespiertaATodosLosEsperadores()
    {
        var controller = new AdaptivePrefetchController(1, 1, 8);
        var cola = 1;

        var primero = controller.WaitForCapacityAsync(() => cola, CancellationToken.None);
        var segundo = controller.WaitForCapacityAsync(() => cola, CancellationToken.None);
        Assert.False(primero.IsCompleted);
        Assert.False(segundo.IsCompleted);

        cola = 0;
        controller.OnFragmentConsumed();

        await Task.WhenAll(primero, segundo).WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Prefetch_LaCancelacionLiberaLaEspera()
    {
        var controller = new AdaptivePrefetchController(1, 1, 8);
        using var cts = new CancellationTokenSource();

        var espera = controller.WaitForCapacityAsync(() => 1, cts.Token);
        Assert.False(espera.IsCompleted);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => espera.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Prefetch_SubirElObjetivoDespiertaAlProductor()
    {
        var controller = new AdaptivePrefetchController(1, 1, 8);
        var espera = controller.WaitForCapacityAsync(() => 1, CancellationToken.None);
        Assert.False(espera.IsCompleted);

        // Síntesis más lenta que reproducción: el objetivo sube y hay hueco nuevo.
        controller.RecordPlayback(TimeSpan.FromMilliseconds(10));
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(500));

        await espera.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(controller.Target > 1);
    }

    [Fact]
    public async Task Prefetch_ResetDespiertaYVuelveAlObjetivoInicial()
    {
        var controller = new AdaptivePrefetchController(3, 1, 8);
        controller.RecordPlayback(TimeSpan.FromMilliseconds(100));
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(900));
        Assert.NotEqual(3, controller.Target);
        var espera = controller.WaitForCapacityAsync(() => 1, CancellationToken.None);

        controller.Reset(initialTarget: 5);

        Assert.Equal(5, controller.Target);
        await espera.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Prefetch_UnRatioEnormeNoDesbordaElCastYAlcanzaElMaximo()
    {
        var controller = new AdaptivePrefetchController(2, 1, 8);

        // Síntesis ~10^12 veces más lenta que reproducción: `(int)Math.Ceiling`
        // desbordaba a int.MinValue y el objetivo caía al mínimo justo cuando
        // hace falta el máximo búfer.
        controller.RecordPlayback(TimeSpan.FromTicks(1));
        controller.RecordSynthesis(TimeSpan.FromDays(1000));

        Assert.Equal(8, controller.Target);
    }

    [Fact]
    public void Prefetch_MedicionesInvalidasOIncompletasNoCambianElObjetivo()
    {
        var controller = new AdaptivePrefetchController(2, 1, 8);

        controller.RecordSynthesis(TimeSpan.FromMilliseconds(-1));
        controller.RecordPlayback(TimeSpan.Zero);
        controller.RecordPlayback(TimeSpan.FromMilliseconds(-5));
        Assert.Equal(2, controller.Target);

        // Solo una de las dos mediciones: todavía no hay ratio que calcular.
        controller.RecordPlayback(TimeSpan.FromMilliseconds(10));
        Assert.Equal(2, controller.Target);

        // Síntesis mucho más rápida que reproducción: baja al mínimo.
        controller.RecordSynthesis(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, controller.Target);
    }
}
