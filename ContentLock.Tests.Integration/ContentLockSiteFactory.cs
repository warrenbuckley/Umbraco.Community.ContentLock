using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Packaging;
using Umbraco.Cms.Core.Services;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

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

        // Umbraco's timed background jobs write to the database whenever they like. On SQLite that can make one of Umbraco's
        // own transactions in a test fail and retry for minutes. Tests that need a job run it themselves.
        builder.ConfigureTestServices(services =>
        {
            foreach (var service in services
                .Where(d => d.ServiceType == typeof(IHostedService)
                    && (d.ImplementationType == typeof(RecurringBackgroundJobHostedServiceRunner)
                        || d.ImplementationType == typeof(DistributedBackgroundJobHostedService)))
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
    /// Starts the site and waits until Umbraco is running and every package's migration plan has finished, including the
    /// starter kit's, which adds content types: a test that changes content types at the same time can fail.
    /// (Umbraco reports RuntimeLevel.Run while unattended package migrations are still running.)
    /// </summary>
    public async Task<IServiceProvider> StartAsync()
    {
        var services = Services; // starts the host
        var runtime = services.GetRequiredService<IRuntimeState>();
        var keyValues = services.GetRequiredService<IKeyValueService>();
        var plans = services.GetRequiredService<PackageMigrationPlanCollection>().ToList();
        List<string> Unfinished() => plans
            .Where(plan => keyValues.GetValue(Umbraco.Cms.Core.Constants.Conventions.Migrations.KeyValuePrefix + plan.Name) != plan.FinalState)
            .Select(plan => plan.Name)
            .ToList();

        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (runtime.Level != RuntimeLevel.Run || Unfinished().Count > 0)
        {
            if (runtime.Level == RuntimeLevel.BootFailed)
            {
                throw new InvalidOperationException("The site failed to boot (see the log above).", runtime.BootFailedException);
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    $"The site didn't finish starting: runtime level {runtime.Level}, unfinished migration plans: {string.Join(", ", Unfinished())}.");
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
