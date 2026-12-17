using System.Security.Cryptography;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// A &lt;machineKey&gt; for web.config: the same keys on every server of a web farm keep forms
/// authentication, view state and anti-forgery tokens valid across servers and app pool recycles.
/// </summary>
public static class MachineKey
{
    public static IReadOnlyList<string> Validations { get; } = ["HMACSHA256", "HMACSHA384", "HMACSHA512", "SHA1"];

    public static IReadOnlyList<string> Decryptions { get; } = ["AES", "3DES"];

    public static string Generate(string validation = "HMACSHA256", string decryption = "AES")
    {
        var validationBytes = validation switch
        {
            "HMACSHA384" => 48,
            "HMACSHA512" => 64,
            "SHA1" => 64,
            _ => 32,
        } * 2;
        var decryptionBytes = decryption == "3DES" ? 24 : 32;
        var v = Convert.ToHexString(RandomNumberGenerator.GetBytes(validationBytes));
        var d = Convert.ToHexString(RandomNumberGenerator.GetBytes(decryptionBytes));
        return $"<machineKey validationKey=\"{v}\"\n            decryptionKey=\"{d}\"\n            validation=\"{validation}\" decryption=\"{decryption}\" />";
    }
}
