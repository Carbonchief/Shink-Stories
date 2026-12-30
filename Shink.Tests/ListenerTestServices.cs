using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Shink.Tests;

internal static class ListenerTestServices
{
    internal sealed class TestListener : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, run) =>
            {
                var email = context.Request.Headers["X-Test-Listener"].ToString();
                if (!string.IsNullOrEmpty(email))
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Email, email)], "Test"));
                return run(context);
            });
            next(app);
        };
    }

    internal static T Stub<T>(Func<string, object?[], object?> respond) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Respond = respond;
        return proxy;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Respond { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Respond(method!.Name, args!);
    }
}
