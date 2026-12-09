using JiraAdoSync.Functions;
using Microsoft.Extensions.Hosting;

// "--check-config <file|->" checks a configuration and exits, without starting the host (#39).
if (ConfigCheck.SourceIn(args) is { } source)
{
    var json = source == "-" ? await Console.In.ReadToEndAsync().ConfigureAwait(false) : await File.ReadAllTextAsync(source).ConfigureAwait(false);
    return ConfigCheck.Run(json, Console.Out);
}

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureServices(SyncHostRegistration.ConfigureServices)
    .Build();

await host.RunAsync().ConfigureAwait(false);
return 0;
