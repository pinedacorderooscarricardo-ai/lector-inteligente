namespace Lector.Core.Abstractions;

/// <summary>
/// Codificación en Base64 con la que algunos hosts guardan la clave del
/// almacén (por ejemplo <c>SecureStorage</c> en Android). Un texto vacío, un
/// Base64 inválido o una longitud distinta de <see cref="IStorageKeyProvider.KeyLength"/>
/// se rechazan sin reemplazar la clave existente.
/// </summary>
public static class StorageKeyEncoding
{
    public static bool TryDecode(string? value, out byte[] key)
    {
        key = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value))
            return false;
        try
        {
            var decoded = Convert.FromBase64String(value);
            if (decoded.Length != IStorageKeyProvider.KeyLength)
                return false;
            key = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
