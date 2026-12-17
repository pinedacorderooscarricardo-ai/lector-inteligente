using Lector.Core.Abstractions;
using Lector.Integration.Support;
using Lector.Shared.Enums;
using Lector.Shared.Models;
using Xunit;

namespace Lector.Integration.Core;

/// <summary>
/// FASE F (clase A): saltos de fragmento y de párrafo sobre el motor real con
/// proveedor sintético determinista. Se comprueba el destino, la sincronización
/// del indicador y que no se pierdan ni dupliquen fragmentos tras el salto.
/// </summary>
[Trait("Clase", "A")]
public sealed class NavigationIntegrationTests
{
    private static readonly TimeSpan Timeout = EngineHarness.DefaultTimeout;

    private const int MaxLength = 60;

    private const string TextoSeis =
        "El gato duerme sobre la alfombra roja. El perro corre por el parque cercano. " +
        "La niña lee un libro interesante. El tren llega puntual a la estación. " +
        "El sol brilla sobre la montaña. La noche trae estrellas y calma.";

    private const string TextoParrafos =
        "El gato duerme sobre la alfombra roja. El perro corre por el parque cercano.\n\n" +
        "La niña lee un libro interesante. El tren llega puntual a la estación.\n\n" +
        "El sol brilla sobre la montaña. La noche trae estrellas y calma.";

    private static (IReadOnlyList<TextSegment> Segments, IReadOnlyList<string> Hashes) Preparar(
        EngineHarness h, string text)
    {
        var segments = EngineHarness.Segment(text, MaxLength);
        return (segments, EngineHarness.ExpectedHashes(h.Provider, segments));
    }

    [Fact]
    public async Task Salto_adelante_durante_reproduccion_reanuda_en_el_destino_y_sincroniza_el_indicador()
    {
        await Evidence.RunAsync("A-12 salto adelante durante reproducción", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); salto +2 mientras suena el fragmento 0.");

            var (segments, expected) = Preparar(h, TextoSeis);
            Assert.True(segments.Count >= 4, $"Se esperaban al menos 4 fragmentos, fueron {segments.Count}.");

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAfterSkip = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 1)
                {
                    secondStarted.TrySetResult();
                    await releaseAfterSkip.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoSeis, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);
            Assert.Equal(0, h.Engine.CurrentStatus.CurrentFragment);

            await h.Engine.SkipAsync(2);
            await secondStarted.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);

            var status = h.Engine.CurrentStatus;
            Assert.Equal(PlaybackState.Playing, status.State);
            Assert.Equal(2, status.CurrentFragment);
            Assert.Equal(segments[2].Text, status.CurrentText);
            Assert.Equal(segments[2].StartIndex, status.FragmentStartIndex);
            Assert.Equal(segments[2].Length, status.FragmentLength);
            Assert.Equal(segments.Count, status.TotalFragments);

            releaseAfterSkip.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);

            var expectedPlays = new[] { expected[0] }.Concat(expected.Skip(2)).ToArray();
            Assert.Equal(expectedPlays, EngineHarness.Hashes(h.Output.Plays));
            Assert.Equal(expected.Skip(2).ToArray(), EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("origen", 0);
            scope.Log("destino", 2);
            scope.Log("generaciones", $"{generation0}->{generation1}");
            scope.Log("fragmentos_reproducidos",
                "0," + string.Join(",", Enumerable.Range(2, segments.Count - 2)));
            scope.Log("indicador_destino", $"{status.CurrentFragment}/{status.FragmentStartIndex}/{status.FragmentLength}");
        });
    }

    [Fact]
    public async Task Salto_atras_durante_reproduccion_reproduce_de_nuevo_desde_el_destino_sin_perdidas()
    {
        await Evidence.RunAsync("A-13 salto atrás durante reproducción", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); salto -1 desde el fragmento 2.");

            var (segments, expected) = Preparar(h, TextoSeis);
            Assert.True(segments.Count >= 4, $"Se esperaban al menos 4 fragmentos, fueron {segments.Count}.");

            var atTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumedAtOne = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseBack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 2)
                {
                    atTwo.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 3)
                {
                    resumedAtOne.TrySetResult();
                    await releaseBack.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoSeis, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await atTwo.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);
            Assert.Equal(2, h.Engine.CurrentStatus.CurrentFragment);
            Assert.Equal(2, h.Output.CompletedCount);

            await h.Engine.SkipAsync(-1);
            await resumedAtOne.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);

            var status = h.Engine.CurrentStatus;
            Assert.Equal(1, status.CurrentFragment);
            Assert.Equal(segments[1].Text, status.CurrentText);
            Assert.Equal(segments[1].StartIndex, status.FragmentStartIndex);

            releaseBack.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);

            var hashes = EngineHarness.Hashes(h.Output.CompletedBuffers);
            Assert.Equal(segments.Count + 1, hashes.Count);
            Assert.Equal(new[] { expected[0], expected[1] }, hashes.Take(2).ToArray());
            Assert.Equal(expected.Skip(1).ToArray(), hashes.Skip(2).ToArray());
            Assert.Equal(new[] { expected[0], expected[1], expected[2] }.Concat(expected.Skip(1)).ToArray(),
                EngineHarness.Hashes(h.Output.Plays));

            var metrics = h.Engine.CurrentMetrics;
            Assert.Equal(segments.Count, metrics.TotalFragments);
            Assert.Equal(segments.Count - 1, metrics.PlayedFragments);
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("origen", 2);
            scope.Log("destino", 1);
            scope.Log("completados_antes_del_salto", 2);
            scope.Log("completados_totales", hashes.Count);
        });
    }

    [Fact]
    public async Task Saltos_consecutivos_durante_reproduccion_recortan_y_sincronizan_cada_destino()
    {
        await Evidence.RunAsync("A-14 saltos consecutivos", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); saltos +1, +2, +100, -100 y +100.");

            var (segments, expected) = Preparar(h, TextoSeis);
            Assert.True(segments.Count >= 4, $"Se esperaban al menos 4 fragmentos, fueron {segments.Count}.");

            var releaseFinal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = (_, _, ct) => releaseFinal.Task.WaitAsync(ct);

            await h.Engine.PlayAsync(new PlaybackRequest(TextoSeis, MaxFragmentLength: MaxLength));
            var generation = h.Engine.CurrentStatus.SessionGeneration;
            await h.Output.WaitForPlayCallsAsync(1, Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation);
            Assert.Equal(0, h.Engine.CurrentStatus.CurrentFragment);

            // La secuencia esperada se deriva del tamaño real del documento: cada
            // salto que cambia de destino reinicia la sesión en ese fragmento y
            // añade exactamente una reproducción iniciada (las anteriores se cortan).
            var expectedPlays = new List<int> { 0 };
            var destination = 0;
            var playCalls = 1;
            foreach (var delta in new[] { 1, 2, 100, -100, 100 })
            {
                var target = (int)Math.Clamp((long)destination + delta, 0, segments.Count - 1);
                if (target == destination)
                {
                    scope.Log($"salto_{delta}", $"sin efecto (destino {target} ya vigente)");
                    continue;
                }

                destination = target;
                var previousGeneration = h.Engine.CurrentStatus.SessionGeneration;
                await h.Engine.SkipAsync(delta);
                var currentGeneration = h.Engine.CurrentStatus.SessionGeneration;
                Assert.True(currentGeneration > previousGeneration);
                playCalls++;
                await h.Output.WaitForPlayCallsAsync(playCalls, Timeout);
                await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, currentGeneration);
                var current = h.Engine.CurrentStatus;
                Assert.Equal(PlaybackState.Playing, current.State);
                Assert.Equal(destination, current.CurrentFragment);
                Assert.Equal(segments[destination].Text, current.CurrentText);
                Assert.Equal(segments[destination].StartIndex, current.FragmentStartIndex);
                expectedPlays.Add(destination);
                scope.Log($"salto_{delta}", $"destino={destination}, generacion={currentGeneration}");
            }

            var finalGeneration = h.Engine.CurrentStatus.SessionGeneration;
            releaseFinal.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, finalGeneration);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(segments.Count - 1, completed.CurrentFragment);
            Assert.Equal(1, h.Output.CompletedCount);
            Assert.Equal(new[] { expected[segments.Count - 1] }, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Equal(expectedPlays.Select(i => expected[i]).ToArray(), EngineHarness.Hashes(h.Output.Plays));
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("saltos", 5);
            scope.Log("completados", h.Output.CompletedCount);
        });
    }

    [Fact]
    public async Task Salto_durante_sintesis_cancela_el_fragmento_en_curso_y_reanuda_en_el_destino()
    {
        await Evidence.RunAsync("A-15 salto durante síntesis", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); síntesis del fragmento 1 bloqueada y salto +2.");

            var segments = EngineHarness.Segment(TextoSeis, MaxLength);
            Assert.True(segments.Count >= 3, $"Se esperaban al menos 3 fragmentos, fueron {segments.Count}.");
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var blockSecond = 1;
            var secondSynthStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Provider.SynthesizeHook = async (request, ct) =>
            {
                if (request.Text == segments[1].Text && Interlocked.Exchange(ref blockSecond, 0) == 1)
                {
                    secondSynthStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
            };

            var firstPlayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumedPlayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstPlayStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 1)
                {
                    resumedPlayStarted.TrySetResult();
                    await releaseResumed.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoSeis, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await firstPlayStarted.Task.WaitAsync(Timeout);
            await secondSynthStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);
            Assert.Single(h.Provider.SynthesizedRequests);
            Assert.Equal(segments[0].Text, h.Provider.SynthesizedRequests[0].Text);

            await h.Engine.SkipAsync(2);
            await resumedPlayStarted.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);

            var status = h.Engine.CurrentStatus;
            Assert.Equal(2, status.CurrentFragment);
            Assert.Equal(segments[2].Text, status.CurrentText);
            Assert.Equal(segments[2].StartIndex, status.FragmentStartIndex);
            Assert.DoesNotContain(h.Provider.SynthesizedRequests, r => r.Text == segments[1].Text);
            Assert.True(h.Provider.StopCalls >= 1);

            releaseResumed.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(new[] { expected[0] }.Concat(expected.Skip(2)).ToArray(),
                EngineHarness.Hashes(h.Output.Plays));
            Assert.Equal(expected.Skip(2).ToArray(), EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("sintesis_bloqueada", segments[1].Text);
            scope.Log("destino", 2);
            scope.Log("sintetizados", h.Provider.SynthesizedRequests.Count);
        });
    }

    [Fact]
    public async Task Salto_desde_pausa_reanuda_en_el_destino()
    {
        await Evidence.RunAsync("A-16 salto desde pausa", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); pausa en fragmento 0 y salto +1.");

            var segments = EngineHarness.Segment(TextoSeis, MaxLength);
            Assert.True(segments.Count >= 2, $"Se esperaban al menos 2 fragmentos, fueron {segments.Count}.");
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var firstPlayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumedPlayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstPlayStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 1)
                {
                    resumedPlayStarted.TrySetResult();
                    await releaseResumed.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoSeis, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await firstPlayStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);
            await h.Engine.PauseAsync();
            await h.Status.WaitForStateAsync(PlaybackState.Paused, Timeout, generation0);
            Assert.Equal(PlaybackState.Paused, h.Engine.State);

            await h.Engine.SkipAsync(1);
            await resumedPlayStarted.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);
            var status = h.Engine.CurrentStatus;
            Assert.Equal(PlaybackState.Playing, status.State);
            Assert.Equal(1, status.CurrentFragment);
            Assert.Equal(segments[1].Text, status.CurrentText);

            releaseResumed.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(new[] { expected[0] }.Concat(expected.Skip(1)).ToArray(),
                EngineHarness.Hashes(h.Output.Plays));
            Assert.Equal(expected.Skip(1).ToArray(), EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Equal(1, h.Output.PauseCalls);
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("estado_previo", PlaybackState.Paused);
            scope.Log("destino", 1);
            scope.Log("estado_final", completed.State);
        });
    }

    [Fact]
    public async Task Saltos_por_parrafo_adelante_y_atras_sincronizan_parrafo_y_fragmento()
    {
        await Evidence.RunAsync("A-17 salto por párrafo adelante", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); tres párrafos de dos fragmentos.");

            var segments = EngineHarness.Segment(TextoParrafos, MaxLength);
            Assert.Equal(6, segments.Count);
            Assert.Equal(0, segments[0].ParagraphIndex);
            Assert.Equal(1, segments[2].ParagraphIndex);
            Assert.Equal(2, segments[4].ParagraphIndex);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 0)
                {
                    firstStarted.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 1)
                {
                    resumed.TrySetResult();
                    await releaseResumed.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoParrafos, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await firstStarted.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);

            await h.Engine.SkipParagraphAsync(2);
            await resumed.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);
            var status = h.Engine.CurrentStatus;
            Assert.Equal(2, status.CurrentParagraph);
            Assert.Equal(3, status.TotalParagraphs);
            Assert.Equal(4, status.CurrentFragment);
            Assert.Equal(segments[4].Text, status.CurrentText);
            Assert.Equal(segments[4].StartIndex, status.FragmentStartIndex);

            releaseResumed.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            Assert.Equal(2, completed.CurrentParagraph);
            Assert.Equal(new[] { expected[0], expected[4], expected[5] }, EngineHarness.Hashes(h.Output.Plays));
            Assert.Equal(new[] { expected[4], expected[5] }, EngineHarness.Hashes(h.Output.CompletedBuffers));
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("parrafo_origen", 0);
            scope.Log("parrafo_destino", 2);
            scope.Log("fragmento_destino", 4);
        });

        await Evidence.RunAsync("A-17 salto por párrafo atrás", async scope =>
        {
            await using var h = new EngineHarness();
            scope.SetProvider(h.Provider.Id);
            scope.SetNotes("Proveedor sintético de prueba (no TTS real); retroceso desde el inicio del párrafo 1.");

            var segments = EngineHarness.Segment(TextoParrafos, MaxLength);
            Assert.Equal(6, segments.Count);
            var expected = EngineHarness.ExpectedHashes(h.Provider, segments);

            var atParagraphOne = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseResumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Output.PlayHandler = async (_, index, ct) =>
            {
                if (index == 2)
                {
                    atParagraphOne.TrySetResult();
                    await Task.Delay(System.Threading.Timeout.Infinite, ct);
                }
                else if (index == 3)
                {
                    resumed.TrySetResult();
                    await releaseResumed.Task.WaitAsync(ct);
                }
            };

            await h.Engine.PlayAsync(new PlaybackRequest(TextoParrafos, MaxFragmentLength: MaxLength));
            var generation0 = h.Engine.CurrentStatus.SessionGeneration;
            await atParagraphOne.Task.WaitAsync(Timeout);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation0);
            Assert.Equal(2, h.Engine.CurrentStatus.CurrentFragment);
            Assert.Equal(1, h.Engine.CurrentStatus.CurrentParagraph);

            await h.Engine.SkipParagraphAsync(-1);
            await resumed.Task.WaitAsync(Timeout);
            var generation1 = h.Engine.CurrentStatus.SessionGeneration;
            Assert.True(generation1 > generation0);
            await h.Status.WaitForStateAsync(PlaybackState.Playing, Timeout, generation1);
            var status = h.Engine.CurrentStatus;
            Assert.Equal(0, status.CurrentParagraph);
            Assert.Equal(0, status.CurrentFragment);
            Assert.Equal(segments[0].Text, status.CurrentText);
            Assert.Equal(segments[0].StartIndex, status.FragmentStartIndex);

            releaseResumed.TrySetResult();
            var completed = await h.Status.WaitForTerminalAsync(PlaybackState.Completed, Timeout, generation1);
            Assert.Equal(PlaybackState.Completed, completed.State);
            var completedHashes = EngineHarness.Hashes(h.Output.CompletedBuffers);
            Assert.Equal(8, completedHashes.Count);
            Assert.Equal(new[] { expected[0], expected[1] }, completedHashes.Take(2).ToArray());
            Assert.Equal(expected, completedHashes.Skip(2).ToArray());
            Assert.Empty(h.Status.Errors);

            scope.SetVoice(h.Provider.CurrentVoiceId);
            scope.Log("parrafo_origen", 1);
            scope.Log("parrafo_destino", 0);
            scope.Log("fragmento_destino", 0);
        });
    }
}
