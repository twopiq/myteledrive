using System.Security.Cryptography;
using TgDisk.Core.Crypto;

namespace TgDisk.Core.Tests;

public class KeyHierarchyTests
{
    private static readonly Argon2Params Fast = new(1024, 1, 1);

    [Fact]
    public void WrapUnwrap_RoundTrips_AndWrongPasswordFails()
    {
        var salt = KeyHierarchy.NewSalt();
        var kek = KeyHierarchy.DeriveKek("sir-parol", salt, Fast);
        var mk = KeyHierarchy.NewMasterKey();
        var wrapped = KeyHierarchy.Wrap(kek, mk);
        Assert.Equal(mk, KeyHierarchy.Unwrap(kek, wrapped));
        var bad = KeyHierarchy.DeriveKek("noto'g'ri", salt, Fast);
        Assert.ThrowsAny<CryptographicException>(() => KeyHierarchy.Unwrap(bad, wrapped));
    }

    [Fact]
    public void PasswordChange_OnlyRewrapsMasterKey()
    {
        var mk = KeyHierarchy.NewMasterKey();
        var salt = KeyHierarchy.NewSalt();
        var w1 = KeyHierarchy.Wrap(KeyHierarchy.DeriveKek("a", salt, Fast), mk);
        var recovered = KeyHierarchy.Unwrap(KeyHierarchy.DeriveKek("a", salt, Fast), w1);
        var w2 = KeyHierarchy.Wrap(KeyHierarchy.DeriveKek("b", salt, Fast), recovered);
        Assert.Equal(KeyHierarchy.DeriveFileKey(mk, [1], 1),
            KeyHierarchy.DeriveFileKey(KeyHierarchy.Unwrap(KeyHierarchy.DeriveKek("b", salt, Fast), w2), [1], 1));
    }

    [Fact]
    public void DerivedKeys_AreDistinctPerFileVersionAndPurpose()
    {
        var mk = KeyHierarchy.NewMasterKey();
        var k1 = KeyHierarchy.DeriveFileKey(mk, [1, 2], 1);
        Assert.NotEqual(k1, KeyHierarchy.DeriveFileKey(mk, [1, 2], 2));
        Assert.NotEqual(k1, KeyHierarchy.DeriveFileKey(mk, [1, 3], 1));
        Assert.NotEqual(k1, KeyHierarchy.DeriveIndexKey(mk));
    }

    [Fact]
    public void Kek_IsDeterministicForSameInputs()
    {
        var salt = new byte[16];
        Assert.Equal(KeyHierarchy.DeriveKek("x", salt, Fast), KeyHierarchy.DeriveKek("x", salt, Fast));
    }
}
