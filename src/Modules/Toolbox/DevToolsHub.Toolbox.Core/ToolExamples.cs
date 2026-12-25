using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// The samples behind "Try an example": small, made-up inputs (a bookstore) that show what each tool does.
/// Nothing in them is real: hosts are example.com or localhost, keys and passwords are placeholders.
/// </summary>
public static class ToolExamples
{
    public const string Json = """{"id":42,"title":"The Pragmatic Programmer","price":39.90,"inStock":true,"tags":["software","classic"],"author":{"name":"Andrew Hunt","born":1964},"published":"2019-09-13T00:00:00Z"}""";

    public const string AppSettings = """
        {
          "ConnectionStrings": {
            "Bookstore": "Server=localhost;Database=Bookstore;Trusted_Connection=True;TrustServerCertificate=True"
          },
          "Logging": {
            "LogLevel": {
              "Default": "Information",
              "Microsoft.AspNetCore": "Warning"
            }
          },
          "Bookstore": {
            "PageSize": 20,
            "Currencies": [ "EUR", "USD" ],
            "Api": { "BaseUrl": "https://api.example.com/", "TimeoutSeconds": 30 }
          }
        }
        """;

    public const string AppSettingsProduction = """
        {
          "ConnectionStrings": {
            "Bookstore": "Server=sql.example.com;Database=Bookstore;User Id=bookstore_app;Password=__from_the_library__"
          },
          "Bookstore": {
            "Api": { "BaseUrl": "https://api.example.com/v2/" }
          }
        }
        """;

    public const string SqlConnectionString =
        "Server=tcp:sql.example.com,1433;Initial Catalog=Bookstore;User ID=bookstore_app;Password=not-a-real-password;Encrypt=True;Connect Timeout=30;Application Name=Bookstore.Api";

    public const string EfCoreLog = """
        info: Microsoft.EntityFrameworkCore.Database.Command[20101]
              Executed DbCommand (12ms) [Parameters=[@__minPrice_0='10.00' (Precision = 18) (Scale = 2), @__p_1='20'], CommandType='Text', CommandTimeout='30']
              SELECT TOP(@__p_1) [b].[Id], [b].[Title], [b].[Price] FROM [Books] AS [b] WHERE [b].[Price] > @__minPrice_0 ORDER BY [b].[Title]
        """;

    public const string CreateTable = """
        CREATE TABLE [dbo].[Books] (
            [Id] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
            [Title] NVARCHAR(200) NOT NULL,
            [Isbn] CHAR(13) NULL,
            [Price] DECIMAL(18,2) NOT NULL,
            [PublishedOn] DATE NULL,
            [AuthorId] INT NOT NULL REFERENCES [dbo].[Authors]([Id]),
            [RowVersion] ROWVERSION NOT NULL
        );
        """;

    public const string FakeJson = """
        {
          "id": 1,
          "reference": "ORD-0042",
          "status": "Paid",
          "createdAt": "2026-12-20T09:15:02Z",
          "customer": {
            "name": "Jane Doe",
            "email": "jane.doe@example.com",
            "birthDate": "1985-04-12",
            "nif": "123456789",
            "address": { "street": "1 Maple Street", "postalCode": "1000-001", "city": "Springfield" }
          },
          "lines": [
            { "isbn": "9780000000001", "title": "The Blue Book", "quantity": 2, "price": 12.50 }
          ],
          "tags": ["gift", "express"]
        }
        """;

    public const string JsonList = """
        {
          "page": 1,
          "books": [
            { "id": 1, "title": "The Pragmatic Programmer", "price": 39.90, "inStock": true, "author": { "name": "Andrew Hunt", "country": "US" }, "tags": ["software", "classic"] },
            { "id": 2, "title": "Clean Code", "price": 34.50, "inStock": false, "author": { "name": "Robert C. Martin", "country": "US" }, "tags": ["software"] },
            { "id": 3, "title": "Refactoring", "price": 42.00, "inStock": true, "author": { "name": "Martin Fowler", "country": "UK" }, "tags": [] },
            { "id": 4, "title": "Domain-Driven Design", "price": 51.25, "inStock": true, "author": { "name": "Eric Evans" }, "discount": 0.1 }
          ]
        }
        """;

    public const string JsonLogs = """
        {"@t":"2026-12-20T09:15:02.113Z","@mt":"Starting Bookstore.Api on {Urls}","Urls":"https://localhost:5001","SourceContext":"Bookstore.Api.Program"}
        {"@t":"2026-12-20T09:15:07.420Z","@mt":"Listed {Count} books for page {Page}","Count":20,"Page":1,"SourceContext":"Bookstore.Api.BooksController","RequestId":"0HN1:00000001"}
        {"@t":"2026-12-20T09:16:11.052Z","@l":"Warning","@mt":"Slow query: {Elapsed} ms","Elapsed":1840,"SourceContext":"Bookstore.Data.BooksRepository","RequestId":"0HN1:00000002"}
        {"@t":"2026-12-20T09:16:12.977Z","@l":"Error","@mt":"Payment failed for order {OrderId}","OrderId":1017,"@x":"System.TimeoutException: The payment service didn't answer in 30 s.\n   at Bookstore.Payments.Client.PayAsync()","SourceContext":"Bookstore.Api.OrdersController","RequestId":"0HN1:00000003"}
        {"@t":"2026-12-20T09:17:30.000Z","@mt":"Cache refreshed in {Elapsed} ms","Elapsed":85,"SourceContext":"Bookstore.Api.CacheWarmer"}
        """;

    public const string Xml = """<catalog><book id="bk101" lang="en"><author>Gambardella, Matthew</author><title>XML Developer's Guide</title><price>44.95</price></book><book id="bk102" lang="pt"><author>Ralls, Kim</author><title>Midnight Rain</title><price>5.95</price></book></catalog>""";

    public const string WebConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <connectionStrings>
            <add name="Bookstore" connectionString="Server=localhost;Database=Bookstore;Trusted_Connection=True" providerName="System.Data.SqlClient" />
          </connectionStrings>
          <appSettings>
            <add key="Environment" value="Development" />
            <add key="ApiBaseUrl" value="https://localhost:5001/" />
          </appSettings>
          <system.web>
            <compilation debug="true" targetFramework="4.8" />
            <customErrors mode="Off" />
          </system.web>
        </configuration>
        """;

    public const string WebConfigTransform = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform">
          <connectionStrings>
            <add name="Bookstore" connectionString="Server=sql.example.com;Database=Bookstore;Integrated Security=True"
                 xdt:Transform="SetAttributes" xdt:Locator="Match(name)" />
          </connectionStrings>
          <appSettings>
            <add key="Environment" value="Production" xdt:Transform="SetAttributes" xdt:Locator="Match(key)" />
            <add key="ApiBaseUrl" value="https://api.example.com/" xdt:Transform="SetAttributes" xdt:Locator="Match(key)" />
          </appSettings>
          <system.web>
            <compilation xdt:Transform="RemoveAttributes(debug)" />
            <customErrors mode="RemoteOnly" xdt:Transform="Replace" />
          </system.web>
        </configuration>
        """;

    public const string DiffOld = """
        public decimal PriceWithTax(Book book)
        {
            var rate = 0.23m;
            return book.Price * (1 + rate);
        }
        """;

    public const string DiffNew = """
        public decimal PriceWithTax(Book book, decimal rate = 0.06m)
        {
            ArgumentNullException.ThrowIfNull(book);
            return Math.Round(book.Price * (1 + rate), 2);
        }
        """;

    public const string RegexPattern = @"(?<isbn>97[89]-?\d{1,5}-?\d+-?\d+-?\d)";

    public const string RegexInput = """
        The Pragmatic Programmer, ISBN 978-0135957059, 39.90 EUR
        Clean Code, ISBN 9780132350884, 34.50 EUR
        Refactoring, no ISBN on file
        """;

    public const string Url = "https://api.example.com/v2/books/search?q=domain%20driven%20design&page=2&pageSize=20&sort=-published#results";

    public const string TextToEscape = """
        Path: C:\Books\new "best sellers"\list.json
        Tab:	end
        """;

    public const string Text = """
        Clean Code
        The Pragmatic Programmer
        Refactoring
        Domain-Driven Design
        Clean Code
        Working Effectively with Legacy Code
        """;

    public const string Cron = "0 */15 8-18 * * MON-FRI";

    public const string Timestamp = "1766222100";

    public const string NumberInput = "0x7FFF";

    public const string GuidText = "0193e1c4-7b5a-7d3e-9f21-6a8c2b4d1e0f";

    public const string Hash = "The Pragmatic Programmer";

    public const string TextToEncode = "Olá, livraria! Price: 39,90 € <special offer>";

    public const string TextToCompress = """
        {"books":[{"id":1,"title":"Clean Code"},{"id":2,"title":"Clean Architecture"},{"id":3,"title":"Clean Craftsmanship"},{"id":4,"title":"The Clean Coder"}]}
        """;

    /// <summary>A small SVG picture as a data URI: Base64 → File shows what it is and saves it.</summary>
    public static string Base64DataUri { get; } = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(
        """<svg xmlns="http://www.w3.org/2000/svg" width="64" height="64"><rect width="64" height="64" rx="12" fill="#4f46e5"/><text x="32" y="41" font-size="22" text-anchor="middle" fill="#fff" font-family="sans-serif">64</text></svg>"""));

    /// <summary>The made-up secret that <see cref="Jwt"/> is signed with.</summary>
    public const string JwtSecret = "example-key-not-a-secret-example-key";

    /// <summary>A JWT made now, signed with <see cref="JwtSecret"/>: it expires in an hour, so the tool shows the time left.</summary>
    public static string Jwt(DateTimeOffset now)
    {
        static string Part(string json) => Base64Url(Encoding.UTF8.GetBytes(json));
        var header = Part("""{"alg":"HS256","typ":"JWT"}""");
        var issued = now.ToUnixTimeSeconds();
        var payload = Part($$"""{"sub":"reader-42","name":"Ana Leitora","role":["reader","reviewer"],"iss":"https://login.example.com/","aud":"bookstore-api","iat":{{issued}},"nbf":{{issued}},"exp":{{issued + 3600}}}""");
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(JwtSecret), Encoding.ASCII.GetBytes(header + "." + payload));
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    /// <summary>A self-signed certificate for localhost, made now, as PEM (no private key).</summary>
    public static string CertificatePem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost, O=Bookstore (example)", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName("bookstore.local");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));
        return certificate.ExportCertificatePem();
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
