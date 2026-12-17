using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public class PasswordTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(20)]
    [InlineData(200)]
    public void Password_has_the_requested_length(int length) =>
        Assert.Equal(length, PasswordGenerator.Generate(new PasswordOptions { Length = length }).Length);

    [Fact]
    public void Every_kind_is_present_when_required()
    {
        var options = new PasswordOptions { Length = 4, RequireEveryKind = true };
        for (var i = 0; i < 200; i++)
        {
            var password = PasswordGenerator.Generate(options);
            Assert.Contains(password, char.IsAsciiLetterUpper);
            Assert.Contains(password, char.IsAsciiLetterLower);
            Assert.Contains(password, char.IsAsciiDigit);
            Assert.Contains(password, c => PasswordOptions.DefaultSymbols.Contains(c, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Only_the_chosen_characters_are_used()
    {
        var options = new PasswordOptions { Length = 64, Uppercase = false, Symbols = false, Lowercase = false, Digits = true };
        Assert.All(PasswordGenerator.Generate(options), c => Assert.True(char.IsAsciiDigit(c)));
    }

    [Fact]
    public void Look_alike_characters_can_be_left_out()
    {
        var options = new PasswordOptions { Length = 1024, ExcludeAmbiguous = true };
        var password = PasswordGenerator.Generate(options);
        Assert.DoesNotContain(password, c => PasswordGenerator.AmbiguousCharacters.Contains(c, StringComparison.Ordinal));
    }

    [Fact]
    public void Custom_symbols_are_used()
    {
        var options = new PasswordOptions { Length = 50, Uppercase = false, Lowercase = false, Digits = false, SymbolSet = "#!" };
        Assert.All(PasswordGenerator.Generate(options), c => Assert.Contains(c, "#!"));
    }

    [Fact]
    public void Bad_options_are_explained()
    {
        Assert.NotNull(PasswordGenerator.Validate(new PasswordOptions { Length = 2 }));
        Assert.NotNull(PasswordGenerator.Validate(new PasswordOptions { Uppercase = false, Lowercase = false, Digits = false, Symbols = false }));
        Assert.Null(PasswordGenerator.Validate(new PasswordOptions()));
        Assert.Throws<ArgumentException>(() => PasswordGenerator.Generate(new PasswordOptions { Length = 1 }));
    }

    [Fact]
    public void Entropy_is_length_times_log2_of_the_pool()
    {
        var options = new PasswordOptions { Length = 10, Uppercase = false, Lowercase = false, Symbols = false };
        Assert.Equal(10 * Math.Log2(10), PasswordGenerator.EntropyBits(options), 6);
        Assert.Equal("Weak", PasswordGenerator.StrengthLabel(33));
        Assert.Equal("Very strong", PasswordGenerator.StrengthLabel(130));
    }

    [Fact]
    public void Passwords_differ()
    {
        var options = new PasswordOptions { Length = 24 };
        var passwords = Enumerable.Range(0, 100).Select(_ => PasswordGenerator.Generate(options)).ToHashSet();
        Assert.Equal(100, passwords.Count);
    }
}
