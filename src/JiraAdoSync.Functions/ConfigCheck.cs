using System.Globalization;
using JiraAdoSync.Core.Config;

namespace JiraAdoSync.Functions;

/// <summary>
/// Checks a configuration before it is applied (#39), with the loader the host uses at startup, so that a mistake in
/// SYNC_CONFIG_JSON is found before it stops the Function:
/// <code>dotnet JiraAdoSync.Functions.dll --check-config config.json</code> or with <c>-</c> for the JSON on standard
/// input. The exit code is 0 for a valid configuration and 1 otherwise; every error is printed on its own line. The
/// settings the configuration names are not read: secrets stay where they are.
/// </summary>
public static class ConfigCheck
{
    /// <summary>The argument that asks for the check instead of starting the host.</summary>
    public const string Argument = "--check-config";

    /// <summary>Checks <paramref name="json"/> and writes the result to <paramref name="output"/>.</summary>
    /// <param name="json">The configuration.</param>
    /// <param name="output">Where the result goes, e.g. the console.</param>
    /// <returns>0 when the configuration is valid, 1 otherwise.</returns>
    public static int Run(string json, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(output);

        var result = SyncConfigLoader.Parse(json);
        if (result.IsValid)
        {
            var count = result.Config!.ProjectMappings.Count;
            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"The configuration is valid: {count} project mapping{(count == 1 ? string.Empty : "s")}."));
            return 0;
        }

        output.WriteLine("The configuration is invalid:");
        foreach (var error in result.Errors)
        {
            output.WriteLine("  " + error);
        }

        return 1;
    }

    /// <summary>
    /// The file named after <see cref="Argument"/> (<c>-</c> for standard input), or null when the arguments do not ask for
    /// the check. Only exactly these two arguments count, so the Functions host's own arguments never do.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    public static string? SourceIn(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return args is [Argument, var source] ? source : null;
    }
}
