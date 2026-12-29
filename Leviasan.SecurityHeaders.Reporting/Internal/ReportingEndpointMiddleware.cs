using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Leviasan.StructuredFieldValues;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Middleware that applies configured reporting endpoints to the <c>Reporting-Endpoints</c> response header.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The header is written right before the response starts and is merged with a value that is already present.
    ///     </para>
    ///     <para>
    ///         An already declared endpoint with the same name and an equivalent URL is kept as is; a different URL keeps the existing value and logs an error, so the response is not broken.
    ///         An existing value that cannot be parsed as a structured dictionary, or an entry that is not a string, is replaced and a warning is logged.
    ///     </para>
    ///     <para>
    ///         A local endpoint is advertised with the path at which it is served: the path base of the request, then the prefix of the route group
    ///         in which the receiver is mapped, then the path of the endpoint. External endpoints are advertised unchanged.
    ///     </para>
    ///     <para>
    ///         A route parameter of the prefix takes its value from the current request; when the request has no such value,
    ///         the endpoint is left out of the header of that response.
    ///     </para>
    /// </remarks>
    /// <param name="next">The next request delegate in the pipeline.</param>
    /// <param name="descriptors">The reporting endpoint descriptors used to build the header entries.</param>
    /// <param name="dataSources">The endpoint data sources of the application, used to find the routes of the mapped report receivers; empty when routing is not registered.</param>
    /// <param name="logger">The logger used to write diagnostic messages.</param>
    internal sealed class ReportingEndpointMiddleware(RequestDelegate next, IEnumerable<ReportingEndpointDescriptor> descriptors, IEnumerable<EndpointDataSource> dataSources, ILogger<ReportingEndpointMiddleware> logger)
    {
        /// <summary>
        /// The HTTP response header name used to declare reporting endpoints.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private const string ReportingEndpointsHeaderName = "Reporting-Endpoints";

        /// <summary>
        /// The next request delegate in the pipeline.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly RequestDelegate _next = next;
        /// <summary>
        /// The provided reporting endpoint descriptors.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly IReadOnlyList<ReportingEndpointDescriptor> _descriptors = [.. descriptors];
        /// <summary>
        /// The endpoint data sources of the application.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly IEnumerable<EndpointDataSource> _dataSources = dataSources;
        /// <summary>
        /// The logger used to write diagnostic messages.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ILogger _logger = logger;
        /// <summary>
        /// The endpoints to advertise, resolved when the first response starts, or <see langword="null"/> before that.
        /// </summary>
        /// <remarks>
        /// The routes are mapped after the middleware is added to the pipeline, so they are read lazily. The value is immutable and is the same for every resolution,
        /// so concurrent first responses may resolve it more than once without harm.
        /// </remarks>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private IReadOnlyList<AdvertisedEndpoint>? _endpoints;

        /// <summary>
        /// Processes the request, registers a response-start callback to apply configured reporting endpoints, and then calls the next middleware.
        /// </summary>
        /// <remarks>
        /// The path base is captured here, not when the response starts: a middleware placed later (for example <c>UsePathBase</c>) restores the original value
        /// when it returns, so the value at the start of the response would depend on when the response happens to start.
        /// </remarks>
        /// <param name="context">The HTTP context for the current request.</param>
        /// <returns>A task that represents the asynchronous middleware operation.</returns>
        public Task InvokeAsync(HttpContext context)
        {
            if (_descriptors.Count > 0)
            {
                context.Response.OnStarting(
                    callback: static state =>
                    {
                        (ReportingEndpointMiddleware middleware, HttpContext httpContext, PathString pathBase) = ((ReportingEndpointMiddleware, HttpContext, PathString))state;
                        middleware.ApplyReportingEndpoints(httpContext, pathBase);
                        return Task.CompletedTask;
                    },
                    state: (this, context, context.Request.PathBase));
            }
            return _next.Invoke(context);
        }
        /// <summary>
        /// Merges the configured endpoints into the response header.
        /// </summary>
        /// <param name="context">The HTTP context whose response header is updated.</param>
        /// <param name="pathBase">The path base of the request, prepended to the path of every local endpoint.</param>
        private void ApplyReportingEndpoints(HttpContext context, PathString pathBase)
        {
            SfDictionary merged = ReadExistingEndpoints(context);
            string basePath = pathBase.ToUriComponent().TrimEnd('/');
            foreach (AdvertisedEndpoint endpoint in _endpoints ??= ResolveEndpoints())
            {
                if (!TryGetUrl(endpoint, basePath, context.Request.RouteValues, out string? url))
                {
                    continue;
                }
                if (merged.TryGetValue(endpoint.Name, out SfMember? existing))
                {
                    if (existing is SfItem { Value: SfBareString existingUrl })
                    {
                        if (UriReferenceComparer.Instance.Equals(existingUrl.Value, url))
                        {
                            continue;
                        }
                        _logger.LogError("Reporting endpoint '{EndpointName}' is already declared with URL '{ExistingUrl}', which conflicts with '{EndpointPath}'", endpoint.Name, existingUrl.Value, url);
                        continue;
                    }
                    _logger.LogWarning("Existing reporting endpoint '{EndpointName}' is not a string and is replaced with '{EndpointPath}'", endpoint.Name, url);
                }
                merged.SetItem(endpoint.Name, new SfItem(new SfBareString(url)));
            }
            if (StructuredFieldSerializer.SerializeDictionary(merged) is string headerValue && headerValue.Length > 0)
            {
                context.Response.Headers[ReportingEndpointsHeaderName] = headerValue;
            }
        }
        /// <summary>
        /// Resolves the endpoints to advertise: a local endpoint gets the prefix of the route at which its receiver is mapped, an external endpoint is taken as declared.
        /// </summary>
        /// <returns>The endpoints to advertise, in the order of declaration; the path of a local endpoint does not include the path base of the request.</returns>
        private List<AdvertisedEndpoint> ResolveEndpoints()
        {
            List<RouteEndpoint> routes = [.. _dataSources.SelectMany(static x => x.Endpoints).OfType<RouteEndpoint>()];
            List<AdvertisedEndpoint> endpoints = [with(_descriptors.Count)];
            foreach (ReportingEndpointDescriptor descriptor in _descriptors)
            {
                endpoints.Add(descriptor is LocalDescriptor local
                    ? new AdvertisedEndpoint(local.Endpoint.Name, GetRoutePrefix(local, routes), local.Endpoint.Path, true)
                    : new AdvertisedEndpoint(descriptor.Endpoint.Name, [], descriptor.Endpoint.Path, false));
            }
            return endpoints;
        }
        /// <summary>
        /// Builds the URL of an endpoint for the current response.
        /// </summary>
        /// <remarks>
        /// A route parameter of the prefix takes its value from the route values of the current request, encoded as a single path segment
        /// (<see cref="Uri.EscapeDataString(string)"/>), so that the receiver gets the same value back.
        /// </remarks>
        /// <param name="endpoint">The endpoint to advertise.</param>
        /// <param name="basePath">The escaped path base of the request without a trailing slash.</param>
        /// <param name="routeValues">The route values of the current request.</param>
        /// <param name="url">When the method returns <see langword="true"/>, the URL to advertise; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if the URL is known; <see langword="false"/> if the request has no value for a route parameter of the prefix.</returns>
        private static bool TryGetUrl(AdvertisedEndpoint endpoint, string basePath, RouteValueDictionary routeValues, [NotNullWhen(true)] out string? url)
        {
            if (!endpoint.IsLocal)
            {
                url = endpoint.Path;
                return true;
            }
            StringBuilder builder = new(basePath);
            foreach (PrefixSegment segment in endpoint.Prefix)
            {
                if (!segment.IsParameter)
                {
                    _ = builder.Append(segment.Value);
                    continue;
                }
                string? value = routeValues.TryGetValue(segment.Value, out object? routeValue) ? Convert.ToString(routeValue, CultureInfo.InvariantCulture) : null;
                if (string.IsNullOrEmpty(value))
                {
                    url = null;
                    return false;
                }
                _ = builder.Append('/').Append(Uri.EscapeDataString(value));
            }
            url = builder.Append(endpoint.Path).ToString();
            return true;
        }
        /// <summary>
        /// Returns the segments that the route of the mapped receiver adds before the path of a local endpoint, for example the prefix of a route group.
        /// </summary>
        /// <param name="descriptor">The descriptor of the local endpoint.</param>
        /// <param name="routes">The routes of the application.</param>
        /// <returns>
        /// The segments of the prefix, or an empty list when the receiver is not mapped, is mapped without a prefix,
        /// or is mapped with a prefix that is not supported (an error is logged, since the path cannot be advertised).
        /// </returns>
        private List<PrefixSegment> GetRoutePrefix(LocalDescriptor descriptor, List<RouteEndpoint> routes)
        {
            RouteEndpoint? route = routes.Find(x => ReferenceEquals(x.Metadata.GetMetadata<LocalDescriptor>(), descriptor));
            if (route is null)
            {
                return [];
            }
            if (TryGetPrefix(route.RoutePattern, descriptor.Path, out List<PrefixSegment> prefix))
            {
                return prefix;
            }
            _logger.LogError(
                "Reporting endpoint '{EndpointName}' is mapped with the route '{RoutePattern}', whose prefix cannot be advertised: a segment of a prefix must be a literal or a single required route parameter (not a catch-all, optional or default-valued one). The endpoint is advertised as '{EndpointPath}' and does not receive reports",
                descriptor.Endpoint.Name, route.RoutePattern.RawText, descriptor.Endpoint.Path);
            return [];
        }
        /// <summary>
        /// Gets the leading segments of a route pattern that precede the path of a local endpoint.
        /// </summary>
        /// <remarks>
        /// The path of a local endpoint is a literal path without empty segments (a trailing slash aside), so it takes as many trailing segments of the pattern as it has segments;
        /// the segments before them come from the route group in which the receiver is mapped.
        /// A segment of the prefix is supported when it is a literal or consists of one required route parameter, such as <c>{tenant}</c> or <c>{tenant:alpha}</c>.
        /// </remarks>
        /// <param name="pattern">The route pattern of the mapped receiver.</param>
        /// <param name="path">The unescaped path of the local endpoint.</param>
        /// <param name="prefix">When the method returns <see langword="true"/>, the segments of the prefix (empty when there are no leading segments).</param>
        /// <returns>
        /// <see langword="true"/> if every leading segment is supported; <see langword="false"/> if one of them is a catch-all, optional or default-valued parameter,
        /// or mixes a parameter with other text.
        /// </returns>
        private static bool TryGetPrefix(RoutePattern pattern, PathString path, out List<PrefixSegment> prefix)
        {
            int count = pattern.PathSegments.Count - path.Value!
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Length;
            prefix = [];
            for (int index = 0; index < count; index++)
            {
                switch (pattern.PathSegments[index].Parts)
                {
                    case [RoutePatternLiteralPart literal]:
                        prefix.Add(new PrefixSegment(new PathString("/" + literal.Content).ToUriComponent(), false));
                        break;
                    case [RoutePatternParameterPart { ParameterKind: RoutePatternParameterKind.Standard, Default: null } parameter]:
                        prefix.Add(new PrefixSegment(parameter.Name, true));
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }
        /// <summary>
        /// Reads the <c>Reporting-Endpoints</c> value that is already present in the response.
        /// </summary>
        /// <param name="context">The HTTP context whose response header is read.</param>
        /// <returns>The parsed dictionary, or an empty dictionary when the header is absent or malformed.</returns>
        private SfDictionary ReadExistingEndpoints(HttpContext context)
        {
            if (!context.Response.Headers.TryGetValue(ReportingEndpointsHeaderName, out StringValues values))
            {
                return new SfDictionary([]);
            }
            string combined = string.Join(',', values.Where(static x => !string.IsNullOrWhiteSpace(x)));
            if (combined.Length == 0)
            {
                return new SfDictionary([]);
            }
            try
            {
                return StructuredFieldParser.ParseDictionary(combined);
            }
            catch (FormatException ex)
            {
                _logger.LogWarning(ex, "Existing '{HeaderName}' value '{HeaderValue}' is not a valid structured dictionary and is replaced", ReportingEndpointsHeaderName, combined);
                return new SfDictionary([]);
            }
        }

        /// <summary>
        /// Represents an endpoint as it is advertised in the header.
        /// </summary>
        /// <param name="Name">The endpoint name.</param>
        /// <param name="Prefix">The segments that the route of the mapped receiver adds before <paramref name="Path"/>; empty for an external endpoint.</param>
        /// <param name="Path">The escaped URL reference; for a local endpoint, the declared path, without the path base of the request and the prefix.</param>
        /// <param name="IsLocal"><see langword="true"/> if the endpoint is served by this application, so the path base of the request and the prefix are prepended to <paramref name="Path"/>; otherwise, <see langword="false"/>.</param>
        private readonly record struct AdvertisedEndpoint(string Name, IReadOnlyList<PrefixSegment> Prefix, string Path, bool IsLocal);
        /// <summary>
        /// Represents a segment of the prefix of a local endpoint.
        /// </summary>
        /// <param name="Value">The escaped literal segment with its leading slash, or the name of the route parameter.</param>
        /// <param name="IsParameter"><see langword="true"/> if the segment is a route parameter whose value is taken from the current request; otherwise, <see langword="false"/>.</param>
        private readonly record struct PrefixSegment(string Value, bool IsParameter);
    }
}