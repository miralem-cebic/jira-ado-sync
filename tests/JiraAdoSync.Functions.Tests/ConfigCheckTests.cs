namespace JiraAdoSync.Functions.Tests;

/// <summary>
/// A configuration can be checked before it is applied (#39): with the loader of the host, every error at once, and an
/// exit code that a script can test. A bad SYNC_CONFIG_JSON otherwise stops the whole Function.
/// </summary>
public class ConfigCheckTests
{
    private const string Valid = """
    {
      "jira": { "siteUrl": "https://example.atlassian.net", "authMode": "apiToken", "apiTokenSetting": "JIRA_API_TOKEN",
                "accountEmail": "sync@example.test", "serviceAccountId": "svc", "webhookSecretSetting": "JIRA_WEBHOOK_SECRET" },
      "azureDevOps": { "organization": "example-org", "authMode": "managedIdentity", "serviceIdentity": "svc-ado",
                       "webhookUserSetting": "ADO_WEBHOOK_USER", "webhookPasswordSetting": "ADO_WEBHOOK_PASSWORD" },
      "conflictPolicy": "lastWriteWins",
      "projectMappings": [ { "jiraProject": "PROJ", "adoProject": "Project", "areaPath": "Project", "statusMap": { "Done": "Closed" } } ]
    }
    """;

    [Fact]
    public void AValidConfigurationPasses()
    {
        using var output = new StringWriter();

        var exitCode = ConfigCheck.Run(Valid, output);

        Assert.Equal(0, exitCode);
        Assert.Contains("valid", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("1 project mapping", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryErrorIsPrintedOnItsOwnLine()
    {
        var broken = Valid
            .Replace("\"lastWriteWins\"", "\"firstWriteWins\"", StringComparison.Ordinal)
            .Replace("\"Done\": \"Closed\"", "\"Done\": \"\"", StringComparison.Ordinal);
        using var output = new StringWriter();

        var exitCode = ConfigCheck.Run(broken, output);

        Assert.Equal(1, exitCode);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.Contains("conflictPolicy", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("statusMap.Done", StringComparison.Ordinal));
    }

    [Fact]
    public void TextThatIsNotJsonFails()
    {
        using var output = new StringWriter();

        Assert.Equal(1, ConfigCheck.Run("jira: yes", output));
        Assert.Contains("Invalid configuration JSON", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "--check-config", "config.json" }, "config.json")]
    [InlineData(new[] { "--check-config", "-" }, "-")]
    public void TheCheckIsAskedForWithItsOwnArgument(string[] args, string source)
    {
        Assert.Equal(source, ConfigCheck.SourceIn(args));
    }

    [Theory]
    [InlineData("")]
    [InlineData("--host 127.0.0.1 --port 7071")]
    [InlineData("--check-config")]
    public void TheHostsOwnArgumentsAreNotACheck(string args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Assert.Null(ConfigCheck.SourceIn(args.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }
}
