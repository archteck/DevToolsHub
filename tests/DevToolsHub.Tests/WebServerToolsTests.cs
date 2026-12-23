using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public class SqlConnectionStringTests
{
    [Fact]
    public void Reads_synonyms_and_explains()
    {
        var info = SqlConnectionString.Parse("server=sql01,1433;database=Bookstore;uid=app;pwd=s3cret;Encrypt=True");
        Assert.True(info.Success);
        Assert.Equal(["Data Source", "Initial Catalog", "User ID", "Password", "Encrypt"], info.Parts.Select(p => p.Name));
        Assert.Contains(info.Warnings, w => w.Contains("password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Pasted_json_value_is_unwrapped_and_quoted_back()
    {
        var info = SqlConnectionString.Parse("\"Server=.;Database=Books;Trusted_Connection=True;Password='a;b'\"");
        Assert.Equal("a;b", info.Parts.Single(p => p.Name == "Password").Value);
        Assert.Contains("Password='a;b'", info.Normalized, StringComparison.Ordinal);
        Assert.Contains("Password=****", SqlConnectionString.Masked(info), StringComparison.Ordinal);
    }

    [Fact]
    public void Points_out_the_usual_mistakes()
    {
        var info = SqlConnectionString.Parse("Server=sql01:1433;Database=Books;Integrated Security=SSPI;User Id=app;Colour=blue");
        Assert.Contains(info.Warnings, w => w.Contains("comma", StringComparison.Ordinal));
        Assert.Contains(info.Warnings, w => w.Contains("ignored", StringComparison.Ordinal));
        Assert.Contains(info.Warnings, w => w.Contains("app pool identity", StringComparison.Ordinal));
        Assert.Contains(info.Warnings, w => w.Contains("colour", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(info.Warnings, w => w.Contains("encrypts by default", StringComparison.Ordinal));
        Assert.False(SqlConnectionString.Parse("Server=x;=oops").Success);
    }

    [Fact]
    public void View_model_builds_the_outputs()
    {
        var vm = new ConnectionStringViewModel(TestHost.Memory()) { Name = "Books", Input = "Server=sql01;Database=Books;User ID=app;Password=x;TrustServerCertificate=True" };
        Assert.Contains(vm.Outputs, o => o.Text.StartsWith("ConnectionStrings__Books=", StringComparison.Ordinal));
        Assert.Contains(vm.Outputs, o => o.Text.Contains("\"Books\": \"Data Source=sql01", StringComparison.Ordinal));
        Assert.Equal("••••••", vm.Parts.Single(p => p.Name == "Password").Shown);
        vm.ShowPassword = true;
        Assert.Equal("x", vm.Parts.Single(p => p.Name == "Password").Shown);
    }
}

public class XdtTransformTests
{
    private const string WebConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <appSettings>
            <add key="Environment" value="Development" />
            <add key="DebugBar" value="true" />
          </appSettings>
          <connectionStrings>
            <add name="Books" connectionString="Server=.;Database=Books" />
          </connectionStrings>
          <system.web>
            <compilation debug="true" targetFramework="4.8" />
            <customErrors mode="Off" />
          </system.web>
        </configuration>
        """;

    private const string Release = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform">
          <appSettings>
            <add key="Environment" value="Production" xdt:Transform="SetAttributes" xdt:Locator="Match(key)" />
            <add key="DebugBar" xdt:Transform="Remove" xdt:Locator="Match(key)" />
            <add key="Cdn" value="https://cdn.bookstore.example" xdt:Transform="Insert" />
          </appSettings>
          <connectionStrings>
            <add name="Books" connectionString="Server=sql01;Database=Books" xdt:Transform="SetAttributes(connectionString)" xdt:Locator="Match(name)" />
          </connectionStrings>
          <system.web>
            <compilation xdt:Transform="RemoveAttributes(debug)" />
            <customErrors mode="RemoteOnly" xdt:Transform="Replace" />
          </system.web>
        </configuration>
        """;

    [Fact]
    public void Applies_the_common_transforms()
    {
        var result = XdtTransform.Apply(WebConfig, Release);
        Assert.True(result.Success, result.Error);
        Assert.Contains("<add key=\"Environment\" value=\"Production\" />", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("DebugBar", result.Text, StringComparison.Ordinal);
        Assert.Contains("<add key=\"Cdn\" value=\"https://cdn.bookstore.example\" />", result.Text, StringComparison.Ordinal);
        Assert.Contains("Server=sql01;Database=Books", result.Text, StringComparison.Ordinal);
        Assert.Contains("<compilation targetFramework=\"4.8\" />", result.Text, StringComparison.Ordinal);
        Assert.Contains("<customErrors mode=\"RemoteOnly\" />", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("xdt", result.Text, StringComparison.Ordinal);
        Assert.StartsWith("<?xml", result.Text, StringComparison.Ordinal);
        Assert.Equal(6, result.Log.Count);
    }

    [Fact]
    public void Condition_xpath_and_insert_if_missing()
    {
        const string transform = """
            <configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform">
              <appSettings>
                <add value="x" xdt:Transform="SetAttributes(value)" xdt:Locator="Condition(@key='Environment' or @key='DebugBar')" />
                <add key="Environment" value="dup" xdt:Transform="InsertIfMissing" xdt:Locator="Match(key)" />
              </appSettings>
              <system.web>
                <httpRuntime xdt:Transform="InsertBefore(/configuration/system.web/compilation)" />
              </system.web>
              <connectionStrings xdt:Transform="RemoveAll" xdt:Locator="XPath(/configuration/connectionStrings)" />
            </configuration>
            """;
        var result = XdtTransform.Apply(WebConfig, transform);
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Text.Split("value=\"x\"").Length - 1);
        Assert.DoesNotContain("dup", result.Text, StringComparison.Ordinal);
        Assert.True(result.Text.IndexOf("<httpRuntime", StringComparison.Ordinal) < result.Text.IndexOf("<compilation", StringComparison.Ordinal));
        Assert.DoesNotContain("connectionStrings", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reports_problems()
    {
        Assert.False(XdtTransform.Apply("<configuration/>", "<other/>").Success);
        Assert.False(XdtTransform.Apply("<configuration>", "<configuration/>").Success);
        Assert.False(XdtTransform.Apply("<configuration><a/></configuration>",
            """<configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform"><a xdt:Transform="Explode"/></configuration>""").Success);
        var missing = XdtTransform.Apply("<configuration/>",
            """<configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform"><a xdt:Transform="Replace"/></configuration>""");
        Assert.Contains(missing.Log, l => l.Contains("found nothing", StringComparison.Ordinal));
    }

    [Fact]
    public void View_model_shows_the_changes()
    {
        var vm = new WebConfigTransformViewModel(TestHost.Memory()) { Source = WebConfig, Transform = Release };
        Assert.Null(vm.Error);
        Assert.Contains(vm.Changes, l => l.Kind == DiffKind.Added && l.Text.Contains("Cdn", StringComparison.Ordinal));
        Assert.Contains("added", vm.Summary, StringComparison.Ordinal);
    }
}

public class AssemblyInspectorTests
{
    [Fact]
    public void Reads_its_own_assembly()
    {
        var report = AssemblyInspector.Read(typeof(SettingsFlattener).Assembly.Location);
        Assert.True(report.Success, report.Error);
        Assert.Equal("DevToolsHub.Toolbox.Core", report.Name);
        string Field(string name) => report.Fields.Single(f => f.Name == name).Value;
        Assert.StartsWith(".NET ", Field("Target framework"), StringComparison.Ordinal);
        Assert.Equal("Any CPU", Field("Platform"));
        Assert.Equal("no", Field("Strong name"));
        Assert.Contains(report.References, r => r.Name == "System.Runtime");
    }

    [Fact]
    public void Reads_a_strong_named_framework_assembly()
    {
        var report = AssemblyInspector.Read(typeof(object).Assembly.Location);
        Assert.True(report.Success);
        Assert.Equal("public key token 7cec85d7bea7798e", report.Fields.Single(f => f.Name == "Strong name").Value);
        Assert.Equal("Release", report.Fields.Single(f => f.Name == "Build").Value);
    }

    [Fact]
    public void Refuses_other_files()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devtoolshub-{Guid.NewGuid():N}.dll");
        File.WriteAllText(path, "not a dll");
        try
        {
            Assert.False(AssemblyInspector.Read(path).Success);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(".NETCoreApp,Version=v8.0", ".NET 8.0")]
    [InlineData(".NETFramework,Version=v4.8", ".NET Framework 4.8")]
    [InlineData(".NETCoreApp,Version=v3.1", ".NET Core 3.1")]
    public void Names_frameworks(string moniker, string start) =>
        Assert.StartsWith(start, AssemblyInspector.Framework(moniker), StringComparison.Ordinal);
}

public class MachineKeyTests
{
    [Fact]
    public void Makes_random_hex_keys()
    {
        var a = MachineKey.Generate();
        var b = MachineKey.Generate("HMACSHA512", "AES");
        Assert.NotEqual(a, MachineKey.Generate());
        Assert.Matches("validationKey=\"[0-9A-F]{128}\"", a);
        Assert.Matches("decryptionKey=\"[0-9A-F]{64}\"", a);
        Assert.Matches("validationKey=\"[0-9A-F]{256}\"", b);
        Assert.Contains("validation=\"HMACSHA512\"", b, StringComparison.Ordinal);
    }
}
