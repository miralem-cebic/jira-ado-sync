using JiraAdoSync.Core.Config;
using JiraAdoSync.Core.Model;

namespace JiraAdoSync.Core.Ports;

/// <summary>
/// Writes to Azure DevOps. The host implements it with the Work Items REST API; <see cref="Ado.AdoPatchBuilder"/>
/// builds the body.
/// </summary>
public interface IAdoClient
{
    /// <summary>
    /// Writes the non-null fields of <paramref name="item"/> to the work item and translates the status through
    /// <paramref name="mapping"/>. The implementation reads the revision first, so that the write fails when the item
    /// changed in between. Throws when the write fails, so that the caller can retry.
    /// </summary>
    /// <param name="workItemId">Azure DevOps work item id.</param>
    /// <param name="item">The field values to write. Null fields are left unchanged.</param>
    /// <param name="mapping">The mapping that translates the Jira status into the ADO state.</param>
    /// <param name="changedAt">
    /// When the change happened on the other side. A field that someone other than the sync changed on the work item
    /// after this time is newer and is not overwritten (#27); its own event syncs it the other way.
    /// </param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task ApplyAsync(
        string workItemId,
        CanonicalItem item,
        ProjectMapping mapping,
        DateTimeOffset changedAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds a work item that the sync created for <paramref name="jiraKey"/> before: one with the tag
    /// <c>jira:&lt;key&gt;</c> in the project of <paramref name="mapping"/>. Returns the lowest id, or null (ADR 0013).
    /// </summary>
    /// <param name="jiraKey">Jira issue key, e.g. <c>PROJ-123</c>.</param>
    /// <param name="mapping">The mapping whose ADO project is searched.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<string?> FindCreatedAsync(string jiraKey, ProjectMapping mapping, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a work item of <paramref name="workItemType"/> with the fields of <paramref name="item"/>, the area path
    /// of <paramref name="mapping"/>, the tag <c>jira:&lt;key&gt;</c> and a link to the Jira issue. Returns its id.
    /// Throws when the create fails, so that the caller can retry.
    /// </summary>
    /// <param name="jiraKey">Jira issue key the work item belongs to.</param>
    /// <param name="workItemType">ADO work item type, e.g. <c>User Story</c>.</param>
    /// <param name="item">The field values of the new work item.</param>
    /// <param name="mapping">The mapping with the ADO project, the area path and the status map.</param>
    /// <param name="cancellationToken">Cancels the create.</param>
    Task<string> CreateAsync(
        string jiraKey,
        string workItemType,
        CanonicalItem item,
        ProjectMapping mapping,
        CancellationToken cancellationToken);

    /// <summary>
    /// Moves a work item to the recycle bin. Used only for a duplicate the caller created itself and lost (ADR 0013).
    /// </summary>
    /// <param name="workItemId">Azure DevOps work item id.</param>
    /// <param name="mapping">The mapping with the ADO project.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    Task DeleteAsync(string workItemId, ProjectMapping mapping, CancellationToken cancellationToken);
}
