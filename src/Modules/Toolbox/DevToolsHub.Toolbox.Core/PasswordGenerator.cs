using System.Security.Cryptography;

namespace DevToolsHub.Toolbox.Core;

public sealed record PasswordOptions
{
    public const int MinLength = 4;
    public const int MaxLength = 1024;
    public const string DefaultSymbols = "!@#$%^&*()-_=+[]{};:,.<>?/~";

    public int Length { get; init; } = 20;

    public bool Uppercase { get; init; } = true;

    public bool Lowercase { get; init; } = true;

    public bool Digits { get; init; } = true;

    public bool Symbols { get; init; } = true;

    public string SymbolSet { get; init; } = DefaultSymbols;

    /// <summary>Leave out characters that look alike: 0 O o, 1 l I |, and quotes.</summary>
    public bool ExcludeAmbiguous { get; init; }

    /// <summary>At least one character of every chosen kind.</summary>
    public bool RequireEveryKind { get; init; } = true;
}

/// <summary>Random passwords from the operating system's secure random number generator.</summary>
public static class PasswordGenerator
{
    public const string UppercaseLetters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string LowercaseLetters = "abcdefghijklmnopqrstuvwxyz";
    public const string DigitCharacters = "0123456789";
    public const string AmbiguousCharacters = "0Oo1lI|`'\"";

    /// <summary>The sets of characters the options allow, one per kind, without duplicates.</summary>
    public static IReadOnlyList<string> CharacterSets(PasswordOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var sets = new List<string>();
        var used = new HashSet<char>();
        void Add(bool enabled, string characters)
        {
            if (!enabled)
            {
                return;
            }

            var set = new string([.. characters.Where(c => !char.IsWhiteSpace(c)
                && !(options.ExcludeAmbiguous && AmbiguousCharacters.Contains(c, StringComparison.Ordinal))
                && used.Add(c))]);
            if (set.Length > 0)
            {
                sets.Add(set);
            }
        }

        Add(options.Uppercase, UppercaseLetters);
        Add(options.Lowercase, LowercaseLetters);
        Add(options.Digits, DigitCharacters);
        Add(options.Symbols, options.SymbolSet ?? string.Empty);
        return sets;
    }

    /// <summary>Why these options can't make a password, or null when they can.</summary>
    public static string? Validate(PasswordOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Length is < PasswordOptions.MinLength or > PasswordOptions.MaxLength)
        {
            return $"Length must be between {PasswordOptions.MinLength} and {PasswordOptions.MaxLength}.";
        }

        var sets = CharacterSets(options);
        if (sets.Count == 0)
        {
            return "Choose at least one kind of character.";
        }

        return options.RequireEveryKind && options.Length < sets.Count
            ? $"A password with {sets.Count} kinds of character needs at least {sets.Count} characters."
            : null;
    }

    public static string Generate(PasswordOptions options)
    {
        var error = Validate(options);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(options));
        }

        var sets = CharacterSets(options);
        var pool = string.Concat(sets);
        var chars = new char[options.Length];
        var next = 0;
        if (options.RequireEveryKind)
        {
            foreach (var set in sets)
            {
                chars[next++] = set[RandomNumberGenerator.GetInt32(set.Length)];
            }
        }

        for (; next < chars.Length; next++)
        {
            chars[next] = pool[RandomNumberGenerator.GetInt32(pool.Length)];
        }

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    /// <summary>Entropy in bits of a password drawn uniformly from the pool: length × log2(pool size).</summary>
    public static double EntropyBits(PasswordOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var poolSize = CharacterSets(options).Sum(s => s.Length);
        return poolSize == 0 ? 0 : options.Length * Math.Log2(poolSize);
    }

    public static string StrengthLabel(double bits) => bits switch
    {
        < 40 => "Weak",
        < 60 => "Fair",
        < 80 => "Good",
        < 128 => "Strong",
        _ => "Very strong",
    };
}
