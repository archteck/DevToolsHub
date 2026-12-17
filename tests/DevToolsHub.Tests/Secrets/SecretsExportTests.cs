using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Tests.Secrets;

public sealed class SecretsExportTests
{
    private static readonly KeyValuePair<string, string>[] s_entries =
    [
        new("ConnectionStrings:Bookstore", "Server=db"),
        new("Payments:Provider:ApiKey", "test-key"),
        new("Debug", "true"),
    ];

    [Fact]
    public void NestsSections()
    {
        var json = SecretsExport.ToNestedJson(s_entries).ReplaceLineEndings("\n");

        Assert.Equal("""
            {
              "Debug": "true",
              "ConnectionStrings": {
                "Bookstore": "Server=db"
              },
              "Payments": {
                "Provider": {
                  "ApiKey": "test-key"
                }
              }
            }
            """, json);
    }

    [Fact]
    public void EnvironmentVariablesUseDoubleUnderscore() =>
        Assert.Equal("ConnectionStrings__Bookstore=Server=db\nPayments__Provider__ApiKey=test-key\nDebug=true\n",
            SecretsExport.ToEnvironmentVariables(s_entries));
}
