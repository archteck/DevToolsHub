# Encode and convert

[← DevToolsHub](../README.md) · [Using the app](using-the-app.md)

Small converters: Base64, tokens, timestamps, C# classes from JSON, certificates, number bases, colours, compression and string literals.

- [File ↔ Base64](#file--base64)
- [Text encoder](#text-encoder)
- [JWT](#jwt)
- [Timestamps](#timestamps)
- [JSON to C# classes](#json-to-c-classes)
- [Certificates](#certificates)
- [Number bases](#number-bases)
- [Colour converter](#colour-converter)
- [GZip and Brotli](#gzip-and-brotli)
- [String escaper](#string-escaper)

## File ↔ Base64

Drop a file to get its Base64, URL-safe Base64 or `data:` URI. Paste Base64 or a data URI to get the file back: the type is recognised from its first bytes (PNG, JPEG, PDF, ZIP, JSON...), and you see it before saving: images, text (JSON formatted) and the list of files of a ZIP (`.nupkg`, `.docx` too). Save it with the right extension, then **Open** it in its app or **Show in folder**; **Open** also works without saving (a copy in the temp folder).

![Base64 to a file, with the files of a ZIP listed before saving](images/base64-preview.png)

## Text encoder

Text to and from Base64, Base64URL, URL encoding, HTML entities, hex (UTF-8) and Unicode escapes, as you type. **Swap** takes the result back as the input.

## JWT

Paste a token (with or without `Bearer`) to see its header, its claims with readable dates and whether it has expired. With the key it also says whether the signature is right: a shared secret (as text or Base64), a PEM public key or certificate, or a JWK or a whole key set, as the issuer publishes at the `jwks_uri` of its `/.well-known/openid-configuration`. Checks HS, RS, PS and ES, each with 256, 384 and 512.

**Create a token** signs one to test your own API: write the claims, choose the algorithm and when it expires (or one that already did), and paste the key the API trusts or make a new one. **Copy as header** gives the `Authorization: Bearer` line for an `.http` file, and **Create one like it** starts from the claims of a token you read. It warns when a secret is shorter than the algorithm asks for.

Tokens and keys stay in memory until you close the tool: never in the settings, never in the log, and nothing goes on the network.

![A token with its signature checked](images/jwt.png)

![A test token signed with a new key](images/jwt-create.png)

## Timestamps

Unix seconds, milliseconds or microseconds, .NET ticks or a date, shown as ISO 8601 (UTC and local), RFC 1123, ticks and "3 days ago".

## JSON to C# classes

Paste JSON to get C# classes or records: types inferred from the values (int, long, double, bool, Guid, dates, lists, nested classes), properties missing from some items become nullable, and `[JsonPropertyName]` where the JSON name differs.

## Certificates

Open or drop a `.cer`, `.crt`, `.pem`, `.pfx` or `.p12` (or paste PEM) to see subject, issuer, validity (with a warning before it expires), thumbprints, SANs, key and usages. Passwords for `.pfx` are only kept in memory.

## Number bases

Decimal, hex, binary and octal of numbers of any size (`0xFF`, `0b1010`, `FFh`), and the same bits read as `int` and `long`. The bits show byte by byte: click one to turn it on or off, handy for flags and masks.

![A number in every base, with its bits](images/number-bases.png)

## Colour converter

Type or paste a colour as HEX (`#3b82f6`, `#f80`, `#3b82f680`), `rgb()`/`rgba()`, `hsl()`, `hsv()`, XAML or .NET (`#FF3B82F6`, `0xFF3B82F6`, `Color.FromArgb(...)`) or a CSS name, and copy it in all of those forms. Sliders change the hue, saturation, lightness and opacity; a strip of lighter and darker steps picks a shade. The preview shows the colour as text on white and on black with the WCAG contrast ratio (AA, AAA).

![A colour as HEX, RGB, HSL, HSV, XAML and C#, with its contrast](images/colors.png)

## GZip and Brotli

Text to compressed Base64 and back with GZip, Deflate, zlib or Brotli; the format of pasted data is recognised.

## String escaper

Text to a string literal and back for C# (`"..."` and `@"..."`), JSON, SQL (`N'...'`), XML/HTML, regex and CSV, with or without the quotes. Unescaping takes the literal as it is in the code, quotes included.
