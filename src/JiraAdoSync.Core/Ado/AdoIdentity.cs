using System.Text.Json;

namespace JiraAdoSync.Core.Ado;

/// <summary>Reads the unique name of an Azure DevOps identity, in the shapes that service hooks and the REST API use.</summary>
public static class AdoIdentity
{
    /// <summary>
    /// The unique name of an identity. Real service hook deliveries carry <c>id</c>, <c>name</c> and <c>url</c> only, with
    /// the name as "Display name &lt;unique name&gt;"; other shapes have a <c>uniqueName</c> field, or the identity is a
    /// plain string in that form. A display name alone is not unique, so it never counts.
    /// </summary>
    /// <param name="identity">The identity element.</param>
    public static string? UniqueName(JsonElement identity) => identity.ValueKind switch
    {
        JsonValueKind.Object => JsonHelpers.GetString(identity, "uniqueName")
            ?? UniqueNameIn(JsonHelpers.GetString(identity, "name")),
        JsonValueKind.String => UniqueNameIn(identity.GetString()),
        _ => null,
    };

    /// <summary>The text between the last angle brackets of "Display name &lt;unique name&gt;", or null.</summary>
    private static string? UniqueNameIn(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var open = text.LastIndexOf('<');
        var close = text.LastIndexOf('>');
        if (open < 0 || close <= open + 1)
        {
            return null;
        }

        var uniqueName = text[(open + 1)..close].Trim();
        return uniqueName.Length == 0 ? null : uniqueName;
    }
}
