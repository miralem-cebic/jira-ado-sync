using System.Security.Cryptography;
using System.Text;

namespace JiraAdoSync.Core.Model;

/// <summary>
/// Side-neutral representation of the synced fields.
/// Status is always expressed as the Jira status name, so both sides can be compared.
/// A field that is disabled by configuration is null and does not contribute to the hash.
/// </summary>
public sealed record CanonicalItem(
    string? Title,
    string? Description,
    string? JiraStatus,
    string? Assignee)
{
    /// <summary>Stable SHA-256 over the canonical field set. Used for loop prevention.</summary>
    public string Hash()
    {
        var canonical = string.Join(
            '\u001F',
            Title ?? string.Empty,
            Description ?? string.Empty,
            JiraStatus ?? string.Empty,
            Assignee ?? string.Empty);

        return HashOf(canonical);
    }

    /// <summary>The hash of each synced field (#28). A null field hashes like an empty one, as in <see cref="Hash"/>.</summary>
    public FieldHashes FieldHashes() =>
        new(HashOf(Title ?? string.Empty), HashOf(Description ?? string.Empty), HashOf(JiraStatus ?? string.Empty));

    /// <summary>This item with <paramref name="fields"/> set to null, which leaves them unchanged on the target (#27).</summary>
    public CanonicalItem Without(SyncedFields fields) => this with
    {
        Title = fields.HasFlag(SyncedFields.Title) ? null : Title,
        Description = fields.HasFlag(SyncedFields.Description) ? null : Description,
        JiraStatus = fields.HasFlag(SyncedFields.Status) ? null : JiraStatus,
    };

    private static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
