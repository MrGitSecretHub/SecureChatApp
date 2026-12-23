using SecureChat.Core.Crypto;

namespace SecureChat.Core.Tests;

public class RecoveryCodeTests
{
    [Fact]
    public void Generate_ProducesGroupedUniqueCodes()
    {
        var first = RecoveryCode.Generate();
        var second = RecoveryCode.Generate();

        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){5}-[0-9A-HJKMNP-TV-Z]{2}$", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Normalize_FixesCaseSpacesAndLookalikes()
    {
        var normalized = RecoveryCode.Normalize(" abcd-efgh ijkl O0I1L ");

        Assert.Equal("ABCDEFGH1JK100111", normalized);
        Assert.Equal(string.Empty, RecoveryCode.Normalize("   "));
    }

    [Fact]
    public void Normalize_KeepsGeneratedCodeStable()
    {
        var code = RecoveryCode.Generate();
        var normalized = RecoveryCode.Normalize(code);

        Assert.Equal(26, normalized.Length);
        Assert.Equal(normalized, RecoveryCode.Normalize(normalized.ToLowerInvariant()));
    }
}
