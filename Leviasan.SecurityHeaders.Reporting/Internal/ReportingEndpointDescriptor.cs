using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Represents a descriptor for a reporting endpoint.
    /// </summary>
    /// <param name="Endpoint">The reporting endpoint represented by the descriptor.</param>
    internal abstract record ReportingEndpointDescriptor(ReportingEndpoint Endpoint);
    /// <summary>
    /// Represents a descriptor for a local reporting endpoint.
    /// </summary>
    /// <param name="Endpoint">The reporting endpoint represented by the descriptor.</param>
    /// <param name="Options">The reporting behavior and configuration applied to the endpoint.</param>
    /// <param name="Handlers">The factory delegates that create report handlers from an <see cref="IServiceProvider"/>.</param>
    internal sealed record LocalDescriptor(
        ReportingEndpoint Endpoint,
        ReportingEndpointOptions Options,
        IReadOnlyList<Func<IServiceProvider, IReportHandler>> Handlers)
        : ReportingEndpointDescriptor(Endpoint)
    {
        /// <summary>
        /// Gets the path at which reports are received, in the unescaped form compared with <see cref="HttpRequest.Path"/>.
        /// </summary>
        public PathString Path { get; } = PathString.FromUriComponent(Endpoint.Path);
    }
    /// <summary>
    /// Represents a descriptor for an external reporting endpoint.
    /// </summary>
    /// <param name="Endpoint">The reporting endpoint represented by the descriptor.</param>
    internal sealed record ExternalDescriptor(ReportingEndpoint Endpoint) : ReportingEndpointDescriptor(Endpoint);
}