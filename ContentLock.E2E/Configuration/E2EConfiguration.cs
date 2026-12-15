using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;

namespace ContentLock.E2E.Configuration;

/// <summary>
/// An in-memory configuration provider that E2E tests can change at runtime through
/// <c>/umbraco/contentlock-e2e/api/options</c>. It is added last, so its values win over
/// appsettings and environment variables, and changes reach <c>IOptionsMonitor</c> without a restart.
/// E2E only: this project is not part of the shipped package.
/// </summary>
public sealed class E2EConfigurationProvider : ConfigurationProvider
{
    public void SetValues(IEnumerable<KeyValuePair<string, string?>> values)
    {
        foreach (var (key, value) in values)
        {
            Data[key] = value;
        }

        OnReload();
    }

    public void Clear()
    {
        Data.Clear();
        OnReload();
    }
}

public sealed class E2EConfigurationSource(E2EConfigurationProvider provider) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
}

public sealed class E2EConfigurationComposer : IComposer
{
    public void Compose(IUmbracoBuilder builder)
    {
        var provider = new E2EConfigurationProvider();

        // builder.Config is the host's ConfigurationManager, which accepts new sources at any time
        if (builder.Config is IConfigurationBuilder configurationBuilder)
        {
            configurationBuilder.Add(new E2EConfigurationSource(provider));
        }

        builder.Services.AddSingleton(provider);
    }
}
