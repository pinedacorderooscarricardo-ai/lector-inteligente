namespace Lector.Core.Speech;

/// <summary>Progreso de lectura homogéneo para todos los motores y eventos de estado.</summary>
internal static class PlaybackProgress
{
    public static double Fraction(int currentFragment, int totalFragments) =>
        totalFragments == 0
            ? 0
            : Math.Min(1.0, (double)(currentFragment + 1) / totalFragments);
}
