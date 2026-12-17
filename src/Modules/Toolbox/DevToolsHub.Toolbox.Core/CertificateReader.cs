using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public sealed record CertificateField(string Label, string Value);

public sealed record CertificateInfo(
    string Subject,
    string Issuer,
    DateTime NotBefore,
    DateTime NotAfter,
    bool HasPrivateKey,
    bool IsSelfSigned,
    bool IsCertificateAuthority,
    IReadOnlyList<CertificateField> Fields,
    string Pem)
{
    public string CommonName =>
        Subject.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("CN=", StringComparison.Ordinal))?[3..] ?? Subject;

    public bool IsExpiredAt(DateTime now) => now > NotAfter;

    public bool IsNotYetValidAt(DateTime now) => now < NotBefore;
}

public sealed record CertificateReadResult(IReadOnlyList<CertificateInfo> Certificates, string? Error, bool NeedsPassword = false);

/// <summary>Reads X.509 certificates: PEM (one or a chain), DER (.cer/.crt) or PKCS#12 (.pfx/.p12) with its password.</summary>
public static class CertificateReader
{
    public static CertificateReadResult Read(byte[] data, string? password = null)
    {
        if (data.Length == 0)
        {
            return new([], null);
        }

        var text = TryText(data);
        if (text is not null && text.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            return ReadPem(text);
        }

        if (ContentType(data) == X509ContentType.Pkcs12)
        {
            try
            {
                var collection = X509CertificateLoader.LoadPkcs12Collection(data, password, X509KeyStorageFlags.EphemeralKeySet);
                return new([.. collection.Select(Describe)], null);
            }
            catch (CryptographicException) when (string.IsNullOrEmpty(password))
            {
                return new([], "This PKCS#12 file is protected: type its password.", NeedsPassword: true);
            }
            catch (CryptographicException ex)
            {
                return new([], "Couldn't open the PKCS#12 file: " + ex.Message, NeedsPassword: true);
            }
        }

        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(data);
            return new([Describe(cert)], null);
        }
        catch (CryptographicException ex)
        {
            return new([], "Not a certificate (PEM, DER or PKCS#12): " + ex.Message);
        }
    }

    public static CertificateReadResult ReadPem(string pem)
    {
        var collection = new X509Certificate2Collection();
        try
        {
            collection.ImportFromPem(pem);
        }
        catch (CryptographicException ex)
        {
            return new([], "Couldn't read the PEM text: " + ex.Message);
        }

        if (collection.Count == 0)
        {
            return new([], "No CERTIFICATE block found. Private keys alone are not shown.");
        }

        var list = collection.Select(Describe).ToList();
        foreach (var cert in collection)
        {
            cert.Dispose();
        }

        return new(list, null);
    }

    private static X509ContentType ContentType(byte[] data)
    {
        try
        {
            return X509Certificate2.GetCertContentType(data);
        }
        catch (CryptographicException)
        {
            return X509ContentType.Unknown;
        }
    }

    private static string? TryText(byte[] data)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static CertificateInfo Describe(X509Certificate2 cert)
    {
        var inv = CultureInfo.InvariantCulture;
        var fields = new List<CertificateField>
        {
            new("Subject", cert.Subject),
            new("Issuer", cert.Issuer),
            new("Valid from", cert.NotBefore.ToString("yyyy-MM-dd HH:mm", inv)),
            new("Valid until", cert.NotAfter.ToString("yyyy-MM-dd HH:mm", inv)),
            new("Serial number", cert.SerialNumber),
            new("SHA-1 thumbprint", cert.Thumbprint),
            new("SHA-256 thumbprint", cert.GetCertHashString(HashAlgorithmName.SHA256)),
            new("Signature", cert.SignatureAlgorithm.FriendlyName ?? cert.SignatureAlgorithm.Value ?? "?"),
            new("Public key", KeyText(cert)),
        };

        var isCa = false;
        foreach (var extension in cert.Extensions)
        {
            switch (extension)
            {
                case X509SubjectAlternativeNameExtension san:
                    var names = san.EnumerateDnsNames().Concat(san.EnumerateIPAddresses().Select(ip => ip.ToString())).ToList();
                    if (names.Count > 0)
                    {
                        fields.Add(new("Alternative names", string.Join(", ", names)));
                    }

                    break;
                case X509BasicConstraintsExtension basic:
                    isCa = basic.CertificateAuthority;
                    fields.Add(new("Certificate authority", basic.CertificateAuthority
                        ? basic.HasPathLengthConstraint ? $"Yes (path length {basic.PathLengthConstraint})" : "Yes"
                        : "No"));
                    break;
                case X509KeyUsageExtension usage:
                    fields.Add(new("Key usage", usage.KeyUsages.ToString()));
                    break;
                case X509EnhancedKeyUsageExtension eku:
                    fields.Add(new("Extended key usage", string.Join(", ",
                        eku.EnhancedKeyUsages.Cast<Oid>().Select(o => o.FriendlyName ?? o.Value))));
                    break;
            }
        }

        var selfSigned = cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData);
        var pem = PemEncoding.WriteString("CERTIFICATE", cert.RawData);
        return new CertificateInfo(cert.Subject, cert.Issuer, cert.NotBefore, cert.NotAfter, cert.HasPrivateKey, selfSigned, isCa, fields, pem);
    }

    private static string KeyText(X509Certificate2 cert)
    {
        using var rsa = cert.GetRSAPublicKey();
        if (rsa is not null)
        {
            return $"RSA {rsa.KeySize.ToString(CultureInfo.InvariantCulture)} bits";
        }

        using var ecdsa = cert.GetECDsaPublicKey();
        if (ecdsa is not null)
        {
            return $"ECDSA {ecdsa.KeySize.ToString(CultureInfo.InvariantCulture)} bits";
        }

        return cert.PublicKey.Oid.FriendlyName ?? cert.PublicKey.Oid.Value ?? "?";
    }
}
