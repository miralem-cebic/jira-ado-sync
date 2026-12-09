using JiraAdoSync.Core.Config;

namespace JiraAdoSync.Core.Tests;

/// <summary>
/// The loader reports every error at once and never throws for a configuration that is JSON (#33), and it rejects a
/// PAT setting next to the managed identity, which would silently switch the client to the PAT (#41).
/// </summary>
public class ConfigLoaderRobustnessTests
{
    private const string Template = """
    {
      "jira": {
        "siteUrl": "https://example.atlassian.net",
        "authMode": "apiToken",
        "apiTokenSetting": "JIRA_API_TOKEN",
        "accountEmail": "sync@example.test",
        "serviceAccountId": "jira-service-account",
        "webhookSecretSetting": "JIRA_WEBHOOK_SECRET"
      },
      "azureDevOps": {
        "organization": "example-org",
        "authMode": "managedIdentity",
        {{patSetting}}
        "serviceIdentity": "sync-identity",
        "webhookUserSetting": "ADO_WEBHOOK_USER",
        "webhookPasswordSetting": "ADO_WEBHOOK_PASSWORD"
      },
      "conflictPolicy": "lastWriteWins",
      "projectMappings": [ {{mappings}} ]
    }
    """;

    private const string ValidMapping = """
    { "jiraProject": "PROJ", "adoProject": "Project", "areaPath": "Project", "statusMap": { "Done": "Closed" } }
    """;

    private static string Config(string mappings = ValidMapping, string patSetting = "") =>
        Template
            .Replace("{{mappings}}", mappings, StringComparison.Ordinal)
            .Replace("{{patSetting}}", patSetting, StringComparison.Ordinal);

    [Fact]
    public void AMappingThatIsNullIsReported()
    {
        var result = SyncConfigLoader.Parse(Config(mappings: ValidMapping + ", null"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.StartsWith("projectMappings[1]", StringComparison.Ordinal));
    }

    [Fact]
    public void AnAdoStateThatIsNullIsReported()
    {
        var mapping = ValidMapping.Replace("\"Done\": \"Closed\"", "\"Done\": null, \"To Do\": \"New\"", StringComparison.Ordinal);

        var result = SyncConfigLoader.Parse(Config(mappings: mapping));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("statusMap.Done", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryErrorOfAMappingWithoutStatusMapIsReported()
    {
        const string mapping = """
        {
          "jiraProject": "PROJ", "adoProject": "Project", "areaPath": "Project",
          "ignoreJiraStates": [ "" ],
          "createInAdo": { "jiraLabel": "sync ado", "workItemTypes": { "Story": "User Story" } }
        }
        """;

        var errors = SyncConfigLoader.Parse(Config(mappings: mapping)).Errors;

        Assert.Contains(errors, error => error.Contains("statusMap", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("ignoreJiraStates[0]", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("createInAdo.jiraLabel", StringComparison.Ordinal));
    }

    [Fact]
    public void AMissingAreaPathDoesNotHideTheOtherErrors()
    {
        const string mapping = """
        { "jiraProject": "PROJ", "adoProject": "Project", "statusMap": { "Done": "Closed", "Won't do": "Closed" } }
        """;

        var errors = SyncConfigLoader.Parse(Config(mappings: mapping)).Errors;

        Assert.Contains(errors, error => error.Contains("areaPath", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("one-to-one", StringComparison.Ordinal));
    }

    [Fact]
    public void APatSettingNextToTheManagedIdentityIsRejected()
    {
        var result = SyncConfigLoader.Parse(Config(patSetting: "\"patSetting\": \"ADO_PAT\","));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.StartsWith("azureDevOps.patSetting", StringComparison.Ordinal));
    }
}
