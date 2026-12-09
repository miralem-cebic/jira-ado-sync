using Azure.Identity;

namespace JiraAdoSync.Functions.Tests;

/// <summary>
/// In Azure the sync writes to Azure DevOps as the Function's system-assigned identity and nothing else (#45).
/// DefaultAzureCredential would try environment credentials and others first, and could write as another identity.
/// </summary>
public class AdoCredentialTests
{
    [Fact]
    public void TheAdoCredentialIsTheManagedIdentity()
    {
        Assert.IsType<ManagedIdentityCredential>(SyncHostRegistration.AdoCredential());
    }
}
