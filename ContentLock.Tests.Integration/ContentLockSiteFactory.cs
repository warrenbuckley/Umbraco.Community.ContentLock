using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using ContentLock.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;

namespace ContentLock.Tests.Integration;

/// <summary>
/// Boots the ContentLock.Website test site in-process on a new SQLite database file (WAL, like a real site).
/// The unattended install creates the database, and the Clean starter kit adds the pages.
/// </summary>
public sealed class ContentLockSiteFactory : WebApplicationFactory<Program>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), $"contentlock-it-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_dataDirectory);

        // Development: appsettings.Development.json has the unattended install settings
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // A real SQLite file (the default connection string, in a temp folder). Default Timeout is lowered from 30 s
            // to 2 s only so that a hang is cut short: correct code never waits for it.
            ["ConnectionStrings:umbracoDbDSN"] = $"Data Source={Path.Combine(_dataDirectory, "Umbraco.sqlite.db")};Foreign Keys=True;Pooling=True;Default Timeout=2",
            ["ConnectionStrings:umbracoDbDSN_ProviderName"] = "Microsoft.Data.Sqlite",
        }));

        // Lets a test hold one request at its user lookup (UserLookupPause); does nothing unless a test arms it
        builder.ConfigureTestServices(services =>
        {
            var registered = services.Last(d => d.ServiceType == typeof(IUserService));
            services.Remove(registered);
            services.Add(new ServiceDescriptor(
                typeof(IUserService),
                provider => PausableUserServiceProxy.Wrap((IUserService)(registered.ImplementationInstance
                    ?? registered.ImplementationFactory?.Invoke(provider)
                    ?? ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!))),
                registered.Lifetime));
        });
    }

    /// <summary>
    /// Starts the site and waits until Umbraco is running and ContentLock's migration plan has finished.
    /// (Umbraco reports RuntimeLevel.Run while unattended package migrations are still running.)
    /// </summary>
    public async Task<IServiceProvider> StartAsync()
    {
        var services = Services; // starts the host
        var runtime = services.GetRequiredService<IRuntimeState>();
        var keyValues = services.GetRequiredService<IKeyValueService>();
        var plan = new ContentLockMigrationPlan();
        var stateKey = Umbraco.Cms.Core.Constants.Conventions.Migrations.KeyValuePrefix + plan.Name;

        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (runtime.Level != RuntimeLevel.Run || keyValues.GetValue(stateKey) != plan.FinalState)
        {
            if (runtime.Level == RuntimeLevel.BootFailed)
            {
                throw new InvalidOperationException("The site failed to boot (see the log above).", runtime.BootFailedException);
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"The site didn't finish starting: runtime level {runtime.Level}, ContentLock migration state '{keyValues.GetValue(stateKey)}', expected '{plan.FinalState}'.");
            }

            await Task.Delay(250);
        }

        return services;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold the file briefly; it's in the temp folder either way
        }
    }
}
