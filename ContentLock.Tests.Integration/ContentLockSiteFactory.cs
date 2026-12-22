using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.BackgroundJobs;
using Umbraco.Cms.Infrastructure.HostedServices;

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

        // Umbraco's background work (timed jobs and search indexing) uses the database and caches at any moment, which can
        // break a test: a content type it just created goes missing from the cache, or a save waits minutes for SQLite.
        // No test needs it to run by itself; a test that needs a job runs it.
        Type[] backgroundWork =
        [
            typeof(RecurringBackgroundJobHostedServiceRunner),
            typeof(DistributedBackgroundJobHostedService),
            typeof(QueuedHostedService),
        ];
        builder.ConfigureTestServices(services =>
        {
            foreach (var service in services
                .Where(d => d.ServiceType == typeof(IHostedService) && backgroundWork.Contains(d.ImplementationType))
                .ToList())
            {
                services.Remove(service);
            }
        });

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
    /// Starts the site and waits until Umbraco has finished starting up. Umbraco reports RuntimeLevel.Run while it is still
    /// running package migrations, publishing the starter kit's pages and rebuilding caches in the background. A test that
    /// runs at the same time can fail, for example because a content type it created is missing from the cache.
    /// </summary>
    public async Task<IServiceProvider> StartAsync()
    {
        var services = Services; // starts the host
        var startUp = services.GetServices<IHostedService>().OfType<BackgroundService>()
            .Single(x => x.GetType().Name == "UnattendedUpgradeBackgroundService");
        await startUp.ExecuteTask!.WaitAsync(TimeSpan.FromMinutes(3));

        var runtime = services.GetRequiredService<IRuntimeState>();
        if (runtime.Level != RuntimeLevel.Run)
        {
            throw new InvalidOperationException(
                $"The site failed to start (see the log above). Runtime level: {runtime.Level}.", runtime.BootFailedException);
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
