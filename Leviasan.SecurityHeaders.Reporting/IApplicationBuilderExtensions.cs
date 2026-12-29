using System;
using System.Collections.Generic;
using System.Linq;
using Leviasan.SecurityHeaders.Reporting.Internal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Provides extension methods to receive reports and emit the <c>Reporting-Endpoints</c> header.
    /// </summary>
    public static class IApplicationBuilderExtensions
    {
        /// <summary>
        /// Maps a POST handler at the path of every local endpoint declared with <see cref="IServiceCollectionExtensions.AddReporting"/>.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Calling this method more than once registers duplicate endpoints and requests fail with an ambiguous match.
        ///     </para>
        ///     <para>
        ///         Call it inside <see cref="EndpointRoutingApplicationBuilderExtensions.UseEndpoints"/> (or directly on <see cref="WebApplication"/>), that is after <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/>.
        ///         The request passes through the middleware placed between
        ///         <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/> and <see cref="EndpointRoutingApplicationBuilderExtensions.UseEndpoints"/>.
        ///     </para>
        ///     <para>Recommended order:</para>
        ///     <list type="bullet">
        ///         <item>
        ///             <description>
        ///                 <see cref="UsePathBaseExtensions.UsePathBase"/> (when the application is not served at the root of the site),
        ///                 <see cref="ExceptionHandlerExtensions.UseExceptionHandler(IApplicationBuilder)"/>,
        ///                 <see cref="HstsBuilderExtensions.UseHsts"/>,
        ///                 <see cref="HttpsPolicyBuilderExtensions.UseHttpsRedirection"/>.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description><see cref="UseReportingEndpoints"/>.</description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 <see cref="StaticFileExtensions.UseStaticFiles(IApplicationBuilder)"/>,
        ///                 <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/>.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 Middleware that reads endpoint metadata, such as rate limiting,
        ///                 <see cref="CorsMiddlewareExtensions.UseCors(IApplicationBuilder)"/> (required when an endpoint allows cross-origin delivery),
        ///                 <see cref="AuthAppBuilderExtensions.UseAuthentication"/>,
        ///                 <see cref="AuthorizationAppBuilderExtensions.UseAuthorization"/>,
        ///                 <see cref="AntiforgeryApplicationBuilderExtensions.UseAntiforgery"/>.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description><see cref="EndpointRoutingApplicationBuilderExtensions.UseEndpoints"/> with <see cref="MapReportReceivers"/>, then other endpoints.</description>
        ///         </item>
        ///     </list>
        ///     <para>Rationale:</para>
        ///     <list type="bullet">
        ///         <item>
        ///             <description>
        ///                 The endpoints are matched by routing, so conventions such as <see cref="RateLimiterEndpointConventionBuilderExtensions.RequireRateLimiting{TBuilder}(TBuilder, string)"/>
        ///                 or <see cref="RoutingEndpointConventionBuilderExtensions.RequireHost"/> only take effect
        ///                 when the corresponding middleware runs between <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/> and <see cref="EndpointRoutingApplicationBuilderExtensions.UseEndpoints"/>.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 Browsers send reports anonymously. The endpoints are already marked with <see cref="AuthorizationEndpointConventionBuilderExtensions.AllowAnonymous"/>,
        ///                 so authorization middleware will not reject them; do not apply <see cref="AuthorizationEndpointConventionBuilderExtensions.RequireAuthorization{TBuilder}(TBuilder)"/> to the returned builder.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 Antiforgery validation is disabled for these endpoints, so <see cref="AntiforgeryApplicationBuilderExtensions.UseAntiforgery"/> does not reject POST requests without a token.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 An endpoint that allows cross-origin delivery (<see cref="ReportEndpointBuilder.WithOrigins"/> or <see cref="ReportEndpointBuilder.AllowAnyOrigin"/>)
        ///                 gets the framework CORS policy built from its settings, applied with
        ///                 <see cref="CorsEndpointConventionBuilderExtensions.RequireCors{TBuilder}(TBuilder, Action{CorsPolicyBuilder})"/>.
        ///                 The framework CORS middleware answers the preflight and writes the CORS headers, so it must run between
        ///                 <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/> and the endpoints;
        ///                 otherwise the framework throws <see cref="InvalidOperationException"/> when the endpoint is reached.
        ///                 Same-origin endpoints get no CORS policy and do not require it; a preflight request to them is answered by routing with 405.
        ///             </description>
        ///         </item>
        ///         <item>
        ///             <description>
        ///                 Place it after <see cref="HttpsPolicyBuilderExtensions.UseHttpsRedirection"/> so that plain-HTTP requests are not processed.
        ///                 Note that a POST redirected with 307 is often not resent by the client, so such reports are usually lost; reports sent to the advertised HTTPS endpoint are not affected.
        ///             </description>
        ///         </item>
        ///     </list>
        ///     <para>
        ///         The endpoints can be mapped inside a route group (<see cref="EndpointRouteBuilderExtensions.MapGroup(IEndpointRouteBuilder, string)"/>):
        ///         <see cref="UseReportingEndpoints"/> advertises the path at which each endpoint is actually served, that is the prefix of the group followed by the path of the endpoint.
        ///         A segment of the prefix can be a required route parameter (for example <c>/{tenant}</c>): it takes its value from the route values of the current request,
        ///         and the endpoint is left out of the header of a response whose request has no such value.
        ///         A catch-all, optional or default-valued parameter, or a segment that mixes a parameter with other text, is not supported:
        ///         the endpoint is advertised without the prefix and an error is logged.
        ///     </para>
        ///     <para>
        ///         Endpoints are marked anonymous, exempt from antiforgery validation and excluded from API descriptions by default.
        ///         Requests with another method are answered by routing with 405.
        ///         A POST request from an origin that is neither same-origin nor allowed is rejected with 403.
        ///         Additional conventions (for example rate limiting or host restrictions) can be applied to the returned builder.
        ///     </para>
        /// </remarks>
        /// <param name="endpoints">The endpoint route builder to add the endpoints to.</param>
        /// <returns>A builder applying conventions to all mapped endpoints.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="endpoints"/> is <see langword="null"/>.</exception>
        public static IEndpointConventionBuilder MapReportReceivers(this IEndpointRouteBuilder endpoints)
        {
            ArgumentNullException.ThrowIfNull(endpoints);

            List<IEndpointConventionBuilder> mapped = [];
            IServiceProvider services = endpoints.ServiceProvider;
            ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<ReportReceiver>();

            foreach (LocalDescriptor descriptor in services.GetServices<ReportingEndpointDescriptor>().OfType<LocalDescriptor>())
            {
                ReportReceiver receiver = new(descriptor.Endpoint.Name, descriptor.Options, descriptor.Handlers.Select(factory => factory.Invoke(services)), logger);
                IEndpointConventionBuilder endpoint = endpoints.MapMethods(descriptor.Path.Value!, [HttpMethods.Post], receiver.HandleAsync)
                    .AllowAnonymous()
                    .DisableAntiforgery()
                    .ExcludeFromDescription()
                    .WithMetadata(descriptor);

                IEndpointConventionBuilder builder = descriptor.Options.AllowsCrossOrigin
                    ? endpoint.RequireCors(policy => descriptor.Options.ConfigureCorsPolicy(policy))
                    : endpoint;

                mapped.Add(builder);
            }
            return new CompositeEndpointConventionBuilder(mapped);
        }
        /// <summary>
        /// Adds the middleware that emits the <c>Reporting-Endpoints</c> response header declaring every endpoint registered with
        /// <see cref="IServiceCollectionExtensions.AddReporting"/>, so that browsers can resolve to a delivery URL.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The header is an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#name-dictionaries">RFC 9651</see> dictionary
        ///         whose members are the endpoint names and whose values are the endpoint URLs, for example
        ///         <c>Reporting-Endpoints: main="/reports/main", public="/reports/public", vendor="https://reports.vendor.example/r"</c>.
        ///         Both local and external endpoints are included. If no endpoint is registered, the header is not written.
        ///     </para>
        ///     <para>
        ///         The header is written just before the response starts, merged with any <c>Reporting-Endpoints</c> value already set by other code.
        ///         An endpoint with the same name and the same URL is not duplicated; the same name with a different URL keeps the existing value and logs an error, so the response is not broken.
        ///     </para>
        ///     <para>
        ///         The path of a local endpoint is advertised as the browser must request it: the path base of the request (<see cref="HttpRequest.PathBase"/>,
        ///         for example an IIS virtual directory or <see cref="UsePathBaseExtensions.UsePathBase"/>) and the prefix of the route group in which
        ///         <see cref="MapReportReceivers"/> is called are prepended to it. The path base is read when the request enters this middleware,
        ///         so call <see cref="UsePathBaseExtensions.UsePathBase"/> before this method. External endpoints are advertised unchanged.
        ///     </para>
        ///     <para>
        ///         This method is independent of <see cref="MapReportReceivers"/>:
        ///         it only advertises endpoints and does not receive reports. Without it, browsers cannot resolve endpoint names.
        ///         It is the only method needed when all endpoints are external.
        ///     </para>
        ///     <para>
        ///         Call it once and early in the pipeline so the header is present on every response, including error pages and static files:
        ///         after <see cref="UsePathBaseExtensions.UsePathBase"/>, <see cref="ExceptionHandlerExtensions.UseExceptionHandler(IApplicationBuilder)"/>, <see cref="HstsBuilderExtensions.UseHsts"/> and
        ///         <see cref="HttpsPolicyBuilderExtensions.UseHttpsRedirection"/>, and before <see cref="StaticFileExtensions.UseStaticFiles(IApplicationBuilder)"/>,
        ///         <see cref="EndpointRoutingApplicationBuilderExtensions.UseRouting"/>, authentication and endpoints.
        ///         Calling it more than once is not recommended.
        ///     </para>
        /// </remarks>
        /// <param name="builder">The application builder to add the middleware to.</param>
        /// <returns>The same <see cref="IApplicationBuilder"/> instance so that additional middleware can be configured.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="builder"/> is <see langword="null"/>.</exception>
        public static IApplicationBuilder UseReportingEndpoints(this IApplicationBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            return builder.UseMiddleware<ReportingEndpointMiddleware>();
        }
    }
}