using System.Text;

namespace Lector.Infrastructure.Documents;

/// <summary>
/// Presupuesto global de caracteres compartido por todos los extractores de una
/// importación. El límite del archivo en disco (50 MB) no basta: un PDF con varios
/// streams FlateDecode o un EPUB con muchas entradas puede amplificar esa entrada
/// hasta varios GB si cada extractor acota solo su propia pieza.
/// </summary>
public sealed class ImportBudget
{
    /// <summary>~128 MB en UTF-16; holgado para un archivo válido de 50 MB.</summary>
    public const int DefaultMaxTotalChars = 64 * 1024 * 1024;

    /// <summary>Mensaje estable: no debe cambiar aunque cambie el extractor que agota el límite.</summary>
    internal const string ExceededMessage =
        "El texto extraído supera el presupuesto global de la importación.";

    /// <summary>
    /// Distingue el agotamiento del presupuesto de un formato inválido: los
    /// extractores que toleran datos dañados (y siguen con el siguiente flujo)
    /// deben relanzar este caso para detener la importación entera.
    /// </summary>
    public static bool IsExceeded(Exception ex) =>
        ex is InvalidDataException && ex.Message == ExceededMessage;

    private long _remaining;

    public ImportBudget(long maxTotalChars = DefaultMaxTotalChars)
    {
        if (maxTotalChars <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxTotalChars));
        _remaining = maxTotalChars;
    }

    public long RemainingChars => Interlocked.Read(ref _remaining);

    /// <summary>
    /// Reserva caracteres al presupuesto; lanza si la importación se excede.
    /// CompareExchange garantiza que nunca se conceda más de lo disponible,
    /// incluso cuando varios extractores comparten el presupuesto en paralelo.
    /// </summary>
    public void Charge(long chars)
    {
        if (chars <= 0) return;

        var observed = Interlocked.Read(ref _remaining);
        while (true)
        {
            if (observed < chars)
                throw new InvalidDataException(ExceededMessage);

            var previous = Interlocked.CompareExchange(ref _remaining, observed - chars, observed);
            if (previous == observed)
                return;
            observed = previous;
        }
    }
}

/// <summary>
/// Único dueño del buffer de texto de una importación. Toda escritura pasa por
/// aquí y carga el presupuesto <em>antes</em> de copiar los caracteres, de modo
/// que ningún extractor pueda acumular texto sin cargo. Las líneas terminan
/// siempre en '\n' para que el consumo del presupuesto sea determinista en
/// cualquier plataforma.
/// </summary>
public sealed class BudgetStringBuilder
{
    private readonly ImportBudget _budget;
    private readonly StringBuilder _buffer;

    public BudgetStringBuilder(ImportBudget budget, int capacity = 0)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if (capacity < 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _budget = budget;
        _buffer = new StringBuilder(capacity);
    }

    public int Length => _buffer.Length;

    public char this[int index] => _buffer[index];

    public void Append(char value)
    {
        _budget.Charge(1);
        _buffer.Append(value);
    }

    public void Append(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        _budget.Charge(value.Length);
        _buffer.Append(value);
    }

    /// <summary>Añade una línea con salto de línea fijo ('\n'), no Environment.NewLine.</summary>
    public void AppendLine(string value)
    {
        var length = (long)(value?.Length ?? 0);
        _budget.Charge(length + 1);
        if (value is not null)
            _buffer.Append(value);
        _buffer.Append('\n');
    }

    /// <summary>
    /// Carga una cadena ya materializada (el decodificador de TXT produce la suya
    /// completa) sin copiarla a un buffer intermedio.
    /// </summary>
    public static string ChargeMaterialized(ImportBudget budget, string value)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(value);
        budget.Charge(value.Length);
        return value;
    }

    public override string ToString() => _buffer.ToString();
}
