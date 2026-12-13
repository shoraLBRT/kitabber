using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Platform.Http;

/// <summary>
/// The security headers of every API answer (E17-06, ADR-0263): the browser does not guess a content type, does not
/// frame an answer, and sends no referrer from it. An answer of the versioned API is data, never a page, so it also
/// gets a policy that forbids everything a document could load or run. A header the endpoint set itself (a file's
/// own policy, for example) is kept. The edge proxy adds HSTS and the same headers for the site and the admin panel.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>The policy of an answer under <c>/api</c>: no source of any kind, no framing, a sandboxed document.</summary>
    public const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; sandbox";

    /// <summary>Adds the headers to every answer once the endpoint has written its own.</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(static (context, next) =>
        {
            context.Response.OnStarting(static state =>
            {
                var http = (HttpContext)state;
                var headers = http.Response.Headers;
                headers.TryAdd("X-Content-Type-Options", "nosniff");
                headers.TryAdd("X-Frame-Options", "DENY");
                headers.TryAdd("Referrer-Policy", "no-referrer");
                if (http.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
                {
                    headers.TryAdd("Content-Security-Policy", ApiContentSecurityPolicy);
                }

                return Task.CompletedTask;
            }, context);
            return next(context);
        });
    }
}
