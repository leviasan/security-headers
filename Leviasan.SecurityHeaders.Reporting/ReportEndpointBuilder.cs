using System;
using System.Collections.Generic;
using System.Diagnostics;
using Leviasan.SecurityHeaders.Reporting.Internal;
using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Provides a builder for configuring reporting endpoints and registering them with the service collection.
    /// </summary>
    public sealed class ReportEndpointBuilder
    {
        /// <summary>
        /// Represents the reporting configuration options.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ReportingEndpointOptions _options = new();
        /// <summary>
        /// Represents the factory delegates that create report handlers from an <see cref="IServiceProvider"/>.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly List<Func<IServiceProvider, IReportHandler>> _handlers = [];

        /// <summary>
        /// Initializes a new instance of the <see cref="ReportEndpointBuilder"/> class.
        /// </summary>
        internal ReportEndpointBuilder() { }

        /// <summary>
        /// Allows the specified origins to deliver reports cross-origin.
        /// </summary>
        /// <remarks>
        /// The origins form the framework CORS policy of the endpoint (<see cref="Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicyBuilder.WithOrigins"/>), which also allows
        /// the <c>POST</c> method and the <c>Content-Type</c> request header, and requires
        /// <see cref="Microsoft.AspNetCore.Builder.CorsMiddlewareExtensions.UseCors(Microsoft.AspNetCore.Builder.IApplicationBuilder)"/> between routing and the endpoints. Specify an origin as the browser sends it
        /// (<c>scheme://host[:port]</c> without a default port, path or trailing slash); the framework only lower-cases it and converts an internationalized host to punycode.
        /// The receiver rejects a POST request from any other cross-origin <c>Origin</c> with <c>403</c>.
        /// The call can be repeated to add more origins; an empty array adds none. The origins are validated before any of them is added.
        /// </remarks>
        /// <param name="origins">The origins, for example <c>https://app.example.com</c>.</param>
        /// <exception cref="ArgumentException">An element of <paramref name="origins"/> is empty, consists only of white-space characters, or is <c>*</c> (use <see cref="AllowAnyOrigin"/>).</exception>
        /// <exception cref="ArgumentNullException">The <paramref name="origins"/> or one of its elements is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">Any origin was already allowed with <see cref="AllowAnyOrigin"/>.</exception>
        public ReportEndpointBuilder WithOrigins(params string[] origins)
        {
            ArgumentNullException.ThrowIfNull(origins);
            foreach (string origin in origins)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(origin, nameof(origins)); // ArgumentNullException
                if (origin == ReportingEndpointOptions.AnyOrigin)
                {
                    throw new ArgumentException("Use AllowAnyOrigin to allow any origin", nameof(origins));
                }
            }
            if (origins.Length > 0 && _options.AllowedOrigins.Contains(ReportingEndpointOptions.AnyOrigin))
            {
                throw new InvalidOperationException("WithOrigins cannot be combined with AllowAnyOrigin");
            }
            _options.AllowedOrigins.UnionWith(origins);
            return this;
        }
        /// <summary>
        /// Allows any origin to deliver reports.
        /// </summary>
        /// <remarks>
        /// The framework CORS policy of the endpoint allows any origin (<see cref="Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicyBuilder.AllowAnyOrigin"/>) and requires
        /// <see cref="Microsoft.AspNetCore.Builder.CorsMiddlewareExtensions.UseCors(Microsoft.AspNetCore.Builder.IApplicationBuilder)"/> between routing and the endpoints.
        /// </remarks>
        /// <exception cref="InvalidOperationException">Specific origins were already added with <see cref="WithOrigins(string[])"/>.</exception>
        public ReportEndpointBuilder AllowAnyOrigin()
        {
            if (_options.AllowedOrigins.Count > 0 && !_options.AllowedOrigins.Contains(ReportingEndpointOptions.AnyOrigin))
            {
                throw new InvalidOperationException("AllowAnyOrigin cannot be combined with WithOrigins");
            }
            _ = _options.AllowedOrigins.Add(ReportingEndpointOptions.AnyOrigin);
            return this;
        }
        /// <summary>
        /// Sets how long browsers can cache the result of a CORS preflight request, sent as <c>Access-Control-Max-Age</c>.
        /// </summary>
        /// <remarks>
        /// The value becomes the preflight max age of the framework CORS policy of the endpoint;
        /// the framework CORS middleware writes the header on a preflight request with an allowed <c>Origin</c>.
        /// Browsers cap the value (for example, Chromium at 2 hours and Firefox at 24 hours). When not set, the header is omitted and the browser default applies.
        /// </remarks>
        /// <param name="maxAge">The cache duration; fractional seconds are truncated.</param>
        /// <exception cref="ArgumentOutOfRangeException">The <paramref name="maxAge"/> is less than one second.</exception>
        public ReportEndpointBuilder SetPreflightMaxAge(TimeSpan maxAge)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxAge, TimeSpan.FromSeconds(1));
            _options.PreflightMaxAge = maxAge;
            return this;
        }
        /// <summary>
        /// Sets the maximum size of a request body in bytes.
        /// </summary>
        /// <param name="bytes">The maximum size of a request body in bytes.</param>
        /// <exception cref="ArgumentOutOfRangeException">The <paramref name="bytes"/> is not positive.</exception>
        public ReportEndpointBuilder WithMaxBodySize(int bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
            _options.MaxRequestBodySize = bytes;
            return this;
        }
        /// <summary>
        /// Sets the maximum number of reports accepted in a single request.
        /// </summary>
        /// <param name="count">The maximum number of reports accepted in a single request.</param>
        /// <exception cref="ArgumentOutOfRangeException">The <paramref name="count"/> is not positive.</exception>
        public ReportEndpointBuilder WithMaxReports(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            _options.MaxReportsPerRequest = count;
            return this;
        }
        /// <summary>
        /// Adds a handler created through dependency injection; one instance is created for this endpoint.
        /// </summary>
        /// <remarks>
        /// The handler is created with <see cref="ActivatorUtilities"/> from the application (root) service provider when
        /// <see cref="IApplicationBuilderExtensions.MapReportReceivers"/> is called,
        /// and lives as long as the application, so it must be safe for concurrent use.
        /// Do not inject scoped services into its constructor: with scope validation (enabled by default in the Development environment)
        /// the creation throws <see cref="InvalidOperationException"/>, otherwise the scoped service is captured for the application lifetime.
        /// Resolve scoped services per request from <see cref="Microsoft.AspNetCore.Http.HttpContext.RequestServices"/> in <see cref="IReportHandler.HandleAsync"/> instead.
        /// </remarks>
        /// <typeparam name="THandler">The handler type.</typeparam>
        public ReportEndpointBuilder AddHandler<THandler>() where THandler : class, IReportHandler
        {
            _handlers.Add(static services => ActivatorUtilities.CreateInstance<THandler>(services));
            return this;
        }
        /// <summary>
        /// Adds an existing handler instance.
        /// </summary>
        /// <param name="handler">The report handler instance.</param>
        /// <exception cref="ArgumentNullException">The <paramref name="handler"/> is <see langword="null"/>.</exception>
        public ReportEndpointBuilder AddHandler(IReportHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            _handlers.Add(_ => handler);
            return this;
        }
        /// <summary>
        /// Creates a <see cref="LocalDescriptor"/> for the specified reporting endpoint using the configured options and handlers.
        /// </summary>
        /// <param name="endpoint">The reporting endpoint to associate with the descriptor.</param>
        /// <returns>A new <see cref="LocalDescriptor"/> initialized with the endpoint, current options, and current handlers.</returns>
        /// <exception cref="InvalidOperationException">The <paramref name="endpoint"/> has no report handler.</exception>
        internal LocalDescriptor Build(ReportingEndpoint endpoint)
        {
            return _handlers.Count == 0
                ? throw new InvalidOperationException($"The endpoint '{endpoint.Name}' has no report handlers; call AddHandler")
                : new(endpoint, _options, [.. _handlers]);
        }
    }
}