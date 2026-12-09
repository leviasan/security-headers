using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Leviasan.StructuredFieldValues;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Middleware that applies configured reporting endpoints to the <c>Reporting-Endpoints</c> response header.
    /// </summary>
    /// <remarks>
    /// The header is written right before the response starts and is merged with a value that is already present.
    /// An already declared endpoint with the same name and an equivalent URL is kept as is; a different URL keeps the existing value and logs an error, so the response is not broken.
    /// An existing value that cannot be parsed as a structured dictionary, or an entry that is not a string, is replaced and a warning is logged.
    /// </remarks>
    /// <param name="next">The next request delegate in the pipeline.</param>
    /// <param name="descriptors">The reporting endpoint descriptors used to build the header entries.</param>
    /// <param name="logger">The logger used to write diagnostic messages.</param>
    internal sealed class ReportingEndpointMiddleware(RequestDelegate next, IEnumerable<ReportingEndpointDescriptor> descriptors, ILogger<ReportingEndpointMiddleware> logger)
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
        /// The endpoints extracted from the provided reporting endpoint descriptors.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly IReadOnlyList<ReportingEndpoint> _endpoints = [.. descriptors.Select(static x => x.Endpoint)];
        /// <summary>
        /// The logger used to write diagnostic messages.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ILogger _logger = logger;

        /// <summary>
        /// Processes the request, registers a response-start callback to apply configured reporting endpoints, and then calls the next middleware.
        /// </summary>
        /// <param name="context">The HTTP context for the current request.</param>
        /// <returns>A task that represents the asynchronous middleware operation.</returns>
        public Task InvokeAsync(HttpContext context)
        {
            if (_endpoints.Count > 0)
            {
                context.Response.OnStarting(
                    callback: static state =>
                    {
                        (ReportingEndpointMiddleware middleware, HttpContext httpContext) = ((ReportingEndpointMiddleware, HttpContext))state;
                        middleware.ApplyReportingEndpoints(httpContext);
                        return Task.CompletedTask;
                    },
                    state: (this, context));
            }
            return _next.Invoke(context);
        }
        /// <summary>
        /// Merges the configured endpoints into the response header.
        /// </summary>
        /// <param name="context">The HTTP context whose response header is updated.</param>
        private void ApplyReportingEndpoints(HttpContext context)
        {
            SfDictionary merged = ReadExistingEndpoints(context);
            foreach (ReportingEndpoint endpoint in _endpoints)
            {
                if (merged.TryGetValue(endpoint.Name, out SfMember? existing))
                {
                    if (existing is SfItem { Value: SfBareString existingUrl })
                    {
                        if (UriReferenceComparer.Instance.Equals(existingUrl.Value, endpoint.Path))
                        {
                            continue;
                        }
                        _logger.LogError("Reporting endpoint '{EndpointName}' is already declared with URL '{ExistingUrl}', which conflicts with '{EndpointPath}'", endpoint.Name, existingUrl.Value, endpoint.Path);
                        continue;
                    }
                    _logger.LogWarning("Existing reporting endpoint '{EndpointName}' is not a string and is replaced with '{EndpointPath}'", endpoint.Name, endpoint.Path);
                }
                merged.SetItem(endpoint.Name, new SfItem(new SfBareString(endpoint.Path)));
            }
            if (StructuredFieldSerializer.SerializeDictionary(merged) is string headerValue && headerValue.Length > 0)
            {
                context.Response.Headers[ReportingEndpointsHeaderName] = headerValue;
            }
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
    }
}