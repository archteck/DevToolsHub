using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace DevToolsHub.Toolbox.Core;

public sealed record AssemblyField(string Name, string Value);

public sealed record AssemblyReferenceInfo(string Name, string Version);

public sealed record AssemblyReport(
    string Name,
    IReadOnlyList<AssemblyField> Fields,
    IReadOnlyList<AssemblyReferenceInfo> References,
    string? Error)
{
    public bool Success => Error is null;

    /// <summary>The value of a field; empty when the assembly doesn't have it.</summary>
    public string Value(string field) => Fields.FirstOrDefault(f => f.Name == field)?.Value ?? string.Empty;
}

/// <summary>
/// What a .NET DLL or EXE is, read from its metadata without loading it: versions, target framework,
/// Debug or Release, platform and references. Handy to check what is really deployed on a server.
/// </summary>
public static class AssemblyInspector
{
    public static AssemblyReport Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Read(stream, Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AssemblyReport(Path.GetFileName(path), [], [], "Couldn't read the file: " + ex.Message);
        }
    }

    public static AssemblyReport Read(Stream stream, string fileName)
    {
        try
        {
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata)
            {
                return new AssemblyReport(fileName, [], [], $"{fileName} is a native file, not a .NET assembly.");
            }

            var md = pe.GetMetadataReader();
            if (!md.IsAssembly)
            {
                return new AssemblyReport(fileName, [], [], $"{fileName} is a .NET module without an assembly manifest.");
            }

            var def = md.GetAssemblyDefinition();
            var name = md.GetString(def.Name);
            var attributes = ReadAttributes(md, def.GetCustomAttributes());
            var fields = new List<AssemblyField>
            {
                new("Name", name),
                new("Assembly version", def.Version.ToString()),
            };
            Add(fields, "File version", attributes, "AssemblyFileVersionAttribute");
            Add(fields, "Product version", attributes, "AssemblyInformationalVersionAttribute");
            Add(fields, "Target framework", attributes, "TargetFrameworkAttribute", Framework);
            fields.Add(new AssemblyField("Build", BuildKind(attributes)));
            fields.Add(new AssemblyField("Platform", Platform(pe.PEHeaders)));
            fields.Add(new AssemblyField("Culture", def.Culture.IsNil ? "neutral" : NonEmpty(md.GetString(def.Culture), "neutral")));
            var key = md.GetBlobBytes(def.PublicKey);
            fields.Add(new AssemblyField("Strong name", key.Length == 0 ? "no" : "public key token " + Token(key)));
            Add(fields, "Company", attributes, "AssemblyCompanyAttribute");
            Add(fields, "Product", attributes, "AssemblyProductAttribute");
            Add(fields, "Configuration", attributes, "AssemblyConfigurationAttribute");
            fields.Add(new AssemblyField("Kind", pe.PEHeaders.IsExe ? "Program (.exe)" : "Library (.dll)"));
            fields.Add(new AssemblyField("Metadata version", md.MetadataVersion));

            var references = md.AssemblyReferences.Select(h => md.GetAssemblyReference(h))
                .Select(r => new AssemblyReferenceInfo(md.GetString(r.Name), r.Version.ToString()))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new AssemblyReport(name, fields, references, null);
        }
        catch (BadImageFormatException)
        {
            return new AssemblyReport(fileName, [], [], $"{fileName} isn't a .NET assembly.");
        }
        catch (InvalidOperationException ex)
        {
            return new AssemblyReport(fileName, [], [], $"{fileName} couldn't be read: {ex.Message}");
        }
    }

    private static Dictionary<string, object?> ReadAttributes(MetadataReader md, CustomAttributeHandleCollection handles)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var handle in handles)
        {
            var attribute = md.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference)
            {
                continue;
            }

            var ctor = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (ctor.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var typeName = md.GetString(md.GetTypeReference((TypeReferenceHandle)ctor.Parent).Name);
            var blob = md.GetBlobReader(attribute.Value);
            if (blob.Length < 2 || blob.ReadUInt16() != 1)
            {
                continue;
            }

            var signature = md.GetBlobReader(ctor.Signature);
            signature.ReadSignatureHeader();
            var count = signature.ReadCompressedInteger();
            signature.ReadSignatureTypeCode();
            var first = count == 0 ? SignatureTypeCode.Void : signature.ReadSignatureTypeCode();
            try
            {
                result[typeName] = first switch
                {
                    SignatureTypeCode.String => blob.ReadSerializedString(),
                    SignatureTypeCode.Boolean when count == 2 => new[] { blob.ReadBoolean(), blob.ReadBoolean() },
                    SignatureTypeCode.TypeHandle or SignatureTypeCode.Int32 when count == 1 => blob.ReadInt32(),
                    _ => null,
                };
            }
            catch (BadImageFormatException)
            {
                result[typeName] = null;
            }
        }

        return result;
    }

    /// <summary>DebuggableAttribute with "disable optimizations" means a Debug build.</summary>
    private static string BuildKind(Dictionary<string, object?> attributes)
    {
        if (!attributes.TryGetValue("DebuggableAttribute", out var value))
        {
            return "Release";
        }

        var optimizerDisabled = value switch
        {
            int modes => (modes & 0x100) != 0,
            bool[] flags => flags[1],
            _ => false,
        };
        return optimizerDisabled ? "Debug (not optimized)" : "Release";
    }

    private static string Platform(PEHeaders headers)
    {
        var flags = headers.CorHeader?.Flags ?? 0;
        var machine = headers.CoffHeader.Machine;
        return machine switch
        {
            Machine.Amd64 => "x64",
            Machine.Arm64 => "ARM64",
            Machine.Arm or Machine.ArmThumb2 => "ARM",
            _ when (flags & CorFlags.Requires32Bit) != 0 && (flags & CorFlags.Prefers32Bit) != 0 => "Any CPU, 32-bit preferred",
            _ when (flags & CorFlags.Requires32Bit) != 0 => "x86",
            _ => "Any CPU",
        } + ((flags & CorFlags.ILOnly) == 0 ? " (mixed mode: has native code)" : string.Empty);
    }

    /// <summary>".NETCoreApp,Version=v8.0" → ".NET 8.0", ".NETFramework,Version=v4.8" → ".NET Framework 4.8".</summary>
    public static string Framework(string moniker)
    {
        var parts = moniker.Split(",Version=v", 2);
        if (parts.Length != 2)
        {
            return moniker;
        }

        var name = parts[0] switch
        {
            ".NETCoreApp" => Version.TryParse(parts[1], out var v) && v.Major >= 5 ? ".NET" : ".NET Core",
            ".NETFramework" => ".NET Framework",
            ".NETStandard" => ".NET Standard",
            _ => parts[0],
        };
        return $"{name} {parts[1]}  ({moniker})";
    }

    private static void Add(List<AssemblyField> fields, string label, Dictionary<string, object?> attributes, string attribute, Func<string, string>? map = null)
    {
        if (attributes.TryGetValue(attribute, out var value) && value is string { Length: > 0 } text)
        {
            fields.Add(new AssemblyField(label, map is null ? text : map(text)));
        }
    }

    private static string NonEmpty(string value, string fallback) => value.Length == 0 ? fallback : value;

    private static string Token(byte[] publicKey)
    {
#pragma warning disable CA5350 // The public key token is defined by ECMA-335 as the last 8 bytes of the SHA-1 hash.
        var hash = System.Security.Cryptography.SHA1.HashData(publicKey);
#pragma warning restore CA5350
        return Convert.ToHexStringLower([.. hash[^8..].Reverse()]);
    }
}
