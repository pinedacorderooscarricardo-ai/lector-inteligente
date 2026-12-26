using Lector.Core.Abstractions;
using Xunit;

namespace Lector.Core.Tests;

public class StorageKeyEncodingTests
{
    [Fact]
    public void TryDecode_AcceptsBase64OfExactKeyLength()
    {
        var original = Enumerable.Repeat((byte)0x42, IStorageKeyProvider.KeyLength).ToArray();

        var ok = StorageKeyEncoding.TryDecode(Convert.ToBase64String(original), out var decoded);

        Assert.True(ok);
        Assert.Equal(original, decoded);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-es-base64")]
    [InlineData("QUJD")]
    public void TryDecode_RejectsMissingOrMalformedBase64(string? stored)
    {
        var ok = StorageKeyEncoding.TryDecode(stored, out var decoded);

        Assert.False(ok);
        Assert.Empty(decoded);
    }

    [Fact]
    public void TryDecode_RejectsWrongLength()
    {
        var wrong = Convert.ToBase64String(new byte[IStorageKeyProvider.KeyLength - 1]);

        var ok = StorageKeyEncoding.TryDecode(wrong, out var decoded);

        Assert.False(ok);
        Assert.Empty(decoded);
    }
}
