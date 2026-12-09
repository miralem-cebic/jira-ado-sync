using System.Text;
using JiraAdoSync.Core.Webhooks;

namespace JiraAdoSync.Core.Tests;

/// <summary>The hashed comparison of #44 accepts exactly the configured credentials, whatever the length of the others.</summary>
public class CredentialComparisonTests
{
    private static string Basic(string user, string password) =>
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));

    [Theory]
    [InlineData("hook-user", "hook-password", true)]
    [InlineData("hook-user", "hook-password-and-more", false)]
    [InlineData("hook-user", "hook-passwor", false)]
    [InlineData("hook-user", "", false)]
    [InlineData("hook-use", "hook-password", false)]
    [InlineData("", "", false)]
    public void OnlyTheConfiguredCredentialsAreAccepted(string user, string password, bool accepted)
    {
        Assert.Equal(accepted, WebhookAuthenticator.IsValidBasicAuthorization(Basic(user, password), "hook-user", "hook-password"));
    }
}
