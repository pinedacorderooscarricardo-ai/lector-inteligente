using Lector.Core.Abstractions;

namespace Lector.Core.Speech;

/// <summary>
/// Resuelve el fragmento destino de un salto por párrafo sobre la segmentación de
/// la sesión vigente. Contrato (ver <see cref="ISpeechPlaybackEngine.SkipParagraphAsync"/>):
/// hacia adelante va al primer fragmento del párrafo destino (sin efecto si no hay
/// párrafo posterior); hacia atrás, si el fragmento actual no es el primero de su
/// párrafo, primero se coloca en ese inicio y los pasos restantes retroceden
/// párrafos completos con tope en el primer fragmento del documento. Nunca devuelve
/// un índice fuera de <c>[0, totalFragments - 1]</c>.
/// </summary>
internal static class ParagraphNavigation
{
    /// <summary>
    /// Devuelve el fragmento destino o <see langword="null"/> si el salto no tiene
    /// efecto (delta cero, destino igual al actual, índice actual incoherente o
    /// documento vacío).
    /// </summary>
    public static int? ResolveTarget(int currentFragment, int totalFragments,
        IReadOnlyList<TextSegment>? segments, int paragraphDelta)
    {
        if (paragraphDelta == 0 || totalFragments <= 0)
            return null;
        if (currentFragment < 0 || currentFragment >= totalFragments)
            return null;

        // Un segmentador externo puede no declarar párrafos (ParagraphCount == 0) o
        // entregar menos segmentos que el total: cada fragmento es entonces su
        // propio párrafo, de modo que el salto por párrafo degrada a salto por
        // fragmento sin romper ni inventar agrupaciones.
        var usesMetadata = segments is not null &&
                           segments.Count >= totalFragments &&
                           segments[currentFragment].ParagraphCount > 0;

        if (!usesMetadata)
        {
            var fallback = (int)Math.Clamp((long)currentFragment + paragraphDelta, 0, totalFragments - 1);
            return fallback == currentFragment ? null : fallback;
        }

        var list = segments!;
        var currentParagraph = list[currentFragment].ParagraphIndex;
        var paragraphCount = list[currentFragment].ParagraphCount;

        int? FirstFragmentOf(int paragraph)
        {
            for (var i = 0; i < totalFragments; i++)
            {
                if (list[i].ParagraphIndex == paragraph)
                    return i;
            }
            return null;
        }

        if (paragraphDelta > 0)
        {
            var targetParagraph = (int)Math.Min((long)currentParagraph + paragraphDelta, paragraphCount - 1);
            if (targetParagraph <= currentParagraph)
                return null;
            var first = FirstFragmentOf(targetParagraph);
            return first == currentFragment ? null : first;
        }

        var steps = -(long)paragraphDelta;
        int? target = null;
        var startOfCurrent = FirstFragmentOf(currentParagraph);
        if (startOfCurrent is int start && start != currentFragment)
        {
            target = start;
            steps--;
        }

        if (steps > 0)
        {
            var targetParagraph = (int)Math.Max(0L, (long)currentParagraph - steps);
            target = FirstFragmentOf(targetParagraph);
        }

        return target == currentFragment ? null : target;
    }
}
