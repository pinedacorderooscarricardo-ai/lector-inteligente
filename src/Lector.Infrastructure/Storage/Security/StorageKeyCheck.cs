using System.Security.Cryptography;
using Lector.Core.Abstractions;
using Lector.Shared.Errors;

namespace Lector.Infrastructure.Storage.Security;

/// <summary>
/// Testigo HMAC de que la clave entregada es la de esta base. Sin él, una clave
/// equivocada produciría el mismo error que un archivo corrupto y el arranque no
/// podría distinguir ambos casos.
/// </summary>
internal sealed class StorageKeyCheck
{
    private static readonly byte[] KeyCheckMessage = "LectorInteligente/almacen/v1"u8.ToArray();
    private readonly string _path;
    private readonly byte[]? _key;
    private readonly IDiagnosticsSink _diagnostics;

    internal StorageKeyCheck(byte[]? key, string path, IDiagnosticsSink diagnostics)
    {
        _key = key;
        _path = path;
        _diagnostics = diagnostics;
    }

    internal bool Exists => File.Exists(_path);

    internal bool Matches()
    {
        if (_key is null)
            return false;
        try
        {
            return string.Equals(File.ReadAllText(_path).Trim(), Compute(),
                StringComparison.Ordinal);
        }
        catch (UnauthorizedAccessException ex)
        {
            // No poder leer el testigo no demuestra que la clave sea distinta:
            // se conserva el error de permisos para que la UI no ofrezca apartar
            // la base como si fuera un desajuste de clave.
            throw StorageKeyAccessException.AccessDenied(ex);
        }
        catch (IOException ex)
        {
            throw StorageKeyAccessException.TemporarilyUnavailable(ex);
        }
    }

    internal void WriteIfMissing()
    {
        try
        {
            if (!File.Exists(_path))
                File.WriteAllText(_path, Compute());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Log(DiagnosticLevel.Warning, nameof(LocalStore),
                $"No se pudo guardar la verificación de la clave: {ex.Message}", ex);
        }
    }

    private string Compute() => Convert.ToBase64String(
        HMACSHA256.HashData(_key!, KeyCheckMessage));
}
