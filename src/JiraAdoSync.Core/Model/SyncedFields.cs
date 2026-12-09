namespace JiraAdoSync.Core.Model;

/// <summary>The synced fields of an item, as a set (#27).</summary>
[Flags]
public enum SyncedFields
{
    /// <summary>No field.</summary>
    None = 0,

    /// <summary>The title: the Jira summary, the ADO System.Title.</summary>
    Title = 1,

    /// <summary>The description: Jira description, ADO System.Description.</summary>
    Description = 2,

    /// <summary>The status: the Jira status, the ADO System.State.</summary>
    Status = 4,
}
