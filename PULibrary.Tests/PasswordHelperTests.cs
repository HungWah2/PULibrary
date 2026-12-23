using PULibrary.Services;
using Xunit;

namespace PULibrary.Tests;

public class PasswordHelperTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void HashPassword_NullOrWhitespace_ThrowsArgumentException(string? input)
    {
        Assert.Throws<ArgumentException>(() => PasswordHelper.HashPassword(input!));
    }

    [Fact]
    public void HashPassword_Exceeds72AsciiBytes_ThrowsArgumentException()
    {
        string tooLong = new('a', 73);
        var ex = Assert.Throws<ArgumentException>(() => PasswordHelper.HashPassword(tooLong));
        Assert.Contains("72 bytes", ex.Message);
    }

    [Fact]
    public void HashPassword_Exceeds72Utf8BytesWithMultibyteChars_ThrowsArgumentException()
    {
        // 25 CJK characters * 3 UTF-8 bytes = 75 bytes (> 72)
        string multibyteTooLong = new('中', 25);
        Assert.Throws<ArgumentException>(() => PasswordHelper.HashPassword(multibyteTooLong));
    }

    [Fact]
    public void HashPassword_Exactly72Bytes_SucceedsAndVerifies()
    {
        string exact = new('x', 72);
        string hash = PasswordHelper.HashPassword(exact);
        Assert.StartsWith("$2", hash);
        Assert.True(PasswordHelper.VerifyPassword(exact, hash, out bool needsRehash));
        Assert.False(needsRehash);
    }

    [Fact]
    public void HashPassword_TrimsWhitespace_AndVerifiesTrimmed()
    {
        string hash = PasswordHelper.HashPassword("  Secret123  ");
        Assert.True(PasswordHelper.VerifyPassword("Secret123", hash, out bool needsRehash));
        Assert.False(needsRehash);
        Assert.False(PasswordHelper.VerifyPassword("WrongPass", hash, out _));
    }

    [Theory]
    [InlineData(null, "$2a$11$invalid")]
    [InlineData("", "$2a$11$invalid")]
    [InlineData("   ", "$2a$11$invalid")]
    [InlineData("Secret123", null)]
    [InlineData("Secret123", "")]
    [InlineData("Secret123", "   ")]
    public void VerifyPassword_NullOrWhitespace_ReturnsFalse(string? entered, string? stored)
    {
        Assert.False(PasswordHelper.VerifyPassword(entered!, stored!, out bool needsRehash));
        Assert.False(needsRehash);
    }

    [Fact]
    public void VerifyPassword_Over72Bytes_ReturnsFalse()
    {
        string hash = PasswordHelper.HashPassword("Secret123");
        string tooLong = new('a', 73);
        Assert.False(PasswordHelper.VerifyPassword(tooLong, hash, out bool needsRehash));
        Assert.False(needsRehash);
    }

    [Theory]
    [InlineData("$2a$11$corrupted")]
    [InlineData("$2b$99$notavalidhash")]
    [InlineData("$2y$11$")]
    [InlineData("$2x$11$badhash")]
    public void VerifyPassword_CorruptedBCryptHash_ReturnsFalseWithoutThrowing(string badHash)
    {
        Assert.False(PasswordHelper.VerifyPassword("Secret123", badHash, out bool needsRehash));
        Assert.False(needsRehash);
    }

    [Theory]
    [InlineData("AQAAAAIAAYagAAAAEStaffPass123Hash", "StaffPass123")]
    [InlineData("AQAAAAIAAYagAAAAEStaffPass123Hash", "admin")]
    [InlineData("AQAAAAIAAYagAAAAEStaffPass123Hash", "123456")]
    [InlineData("AQAAAAIAAYagAAAAEReaderPass123Hash", "ReaderPass123")]
    [InlineData("AQAAAAIAAYagAAAAEReaderPass123Hash", "123456")]
    [InlineData("LegacyPlaintextPass", "LegacyPlaintextPass")]
    public void VerifyPassword_LegacySeedOrPlaintext_ReturnsTrueAndFlagsRehash(string stored, string entered)
    {
        Assert.True(PasswordHelper.VerifyPassword(entered, stored, out bool needsRehash));
        Assert.True(needsRehash);
    }

    [Fact]
    public void VerifyPassword_LegacySeedWrongPassword_ReturnsFalse()
    {
        Assert.False(PasswordHelper.VerifyPassword("NotTheRightPass", "AQAAAAIAAYagAAAAEStaffPass123Hash", out bool needsRehash));
        Assert.False(needsRehash);
    }
}
