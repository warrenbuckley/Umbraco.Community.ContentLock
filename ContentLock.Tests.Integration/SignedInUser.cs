using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Umbraco.Cms.Core.Models.Membership;
using Umbraco.Cms.Core.Security;

namespace ContentLock.Tests.Integration;

/// <summary>
/// Runs code as if it was called by a Management API request from a signed-in backoffice user: there is a current
/// HttpContext, and Umbraco's backoffice security returns the user.
/// </summary>
public static class SignedInUser
{
    public static async Task<T> RunAsAsync<T>(IServiceProvider services, IUser user, Func<Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            RequestServices = new RequestServices(scope.ServiceProvider, user),
            Request = { Scheme = "https", Host = new HostString("localhost") },
        };
        try
        {
            return await action();
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private sealed class RequestServices(IServiceProvider inner, IUser user) : IServiceProvider
    {
        private readonly IBackOfficeSecurity _security = SecurityProxy.For(user);

        public object? GetService(Type serviceType)
            => serviceType == typeof(IBackOfficeSecurity) ? _security : inner.GetService(serviceType);
    }

    public class SecurityProxy : DispatchProxy
    {
        private IUser _user = null!;

        internal static IBackOfficeSecurity For(IUser user)
        {
            var proxy = Create<IBackOfficeSecurity, SecurityProxy>();
            ((SecurityProxy)(object)proxy)._user = user;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            $"get_{nameof(IBackOfficeSecurity.CurrentUser)}" => _user,
            _ => throw new NotSupportedException($"{method?.Name} isn't faked"),
        };
    }
}
