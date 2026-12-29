using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
        ///     <para>
        ///         The origins form the framework CORS policy of the endpoint (<see cref="Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicyBuilder.WithOrigins"/>), which also allows
        ///         the <c>POST</c> method and the <c>Content-Type</c> request header, and requires
        ///         <see cref="Microsoft.AspNetCore.Builder.CorsMiddlewareExtensions.UseCors(Microsoft.AspNetCore.Builder.IApplicationBuilder)"/> between routing and the endpoints.
        ///         The receiver rejects a POST request from any other cross-origin <c>Origin</c> with <c>403</c>.
        ///     </para>
        ///     <para>
        ///         Each origin is converted to the form in which the browser sends it in the <c>Origin</c> header
        ///         (<see href="https://html.spec.whatwg.org/multipage/browsers.html#ascii-serialisation-of-an-origin">serialization of an origin</see>):
        ///         the scheme and host are lower-cased, an internationalized host is converted to its IDNA (punycode) form, and a default port and a trailing slash are removed
        ///         (<c>HTTPS://App.Example.com:443/</c> → <c>https://app.example.com</c>), so it matches the <c>Origin</c> header exactly.
        ///     </para>
        ///     <para>
        ///         The call can be repeated to add more origins; an empty array adds none. The origins are validated before any of them is added.
        ///     </para>
        /// </remarks>
        /// <param name="origins">The origins, for example <c>https://app.example.com</c>.</param>
        /// <exception cref="ArgumentException">
        /// An element of <paramref name="origins"/> is empty, consists only of white-space characters, or is <c>*</c> (use <see cref="AllowAnyOrigin"/>).
        /// -or- An element of <paramref name="origins"/> is not an origin: it is not an absolute <c>http</c> or <c>https</c> URL with a host,
        /// or it has user information, a path, a query or a fragment (for example <c>null</c>, <c>app.example.com</c>, <c>wss://app.example.com</c> or <c>https://app.example.com/reports</c>).
        /// </exception>
        /// <exception cref="ArgumentNullException">The <paramref name="origins"/> or one of its elements is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">Any origin was already allowed with <see cref="AllowAnyOrigin"/>.</exception>
        public ReportEndpointBuilder WithOrigins(params string[] origins)
        {
            ArgumentNullException.ThrowIfNull(origins);
            string[] serialized = new string[origins.Length];
            for (int index = 0; index < origins.Length; index++)
            {
                string origin = origins[index];
                ArgumentException.ThrowIfNullOrWhiteSpace(origin, nameof(origins)); // ArgumentNullException
                if (origin == ReportingEndpointOptions.AnyOrigin)
                {
                    throw new ArgumentException("Use AllowAnyOrigin to allow any origin", nameof(origins));
                }
                if (!TrySerializeOrigin(origin, out string? value))
                {
                    throw new ArgumentException($"The value '{origin}' must be an origin: an http or https URL with a host and an optional port, without user information, path, query or fragment", nameof(origins));
                }
                serialized[index] = value;
            }
            if (origins.Length > 0 && _options.AllowedOrigins.Contains(ReportingEndpointOptions.AnyOrigin))
            {
                throw new InvalidOperationException("WithOrigins cannot be combined with AllowAnyOrigin");
            }
            _options.AllowedOrigins.UnionWith(serialized);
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
        /// <remarks>
        /// A larger request is rejected with 413 and a warning is logged. The browser decides how many reports it sends in one request,
        /// and a single report can take several kilobytes, so a small limit loses whole deliveries.
        /// </remarks>
        /// <param name="bytes">The maximum size of a request body in bytes.</param>
        /// <exception cref="ArgumentOutOfRangeException">The <paramref name="bytes"/> is not positive.</exception>
        public ReportEndpointBuilder WithMaxBodySize(int bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
            _options.MaxRequestBodySize = bytes;
            return this;
        }
        /// <summary>
        /// Sets the maximum number of reports of a single request that are passed to handlers.
        /// </summary>
        /// <remarks>
        /// The reports that follow in the request are dropped, the request is still answered with 204, and a warning is logged.
        /// Malformed reports, which are skipped, and reports of a type without a handler, which are ignored, do not count.
        /// </remarks>
        /// <param name="count">The maximum number of reports of a single request that are passed to handlers.</param>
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
        /// <summary>
        /// Tries to convert an origin to the form in which the browser sends it in the <c>Origin</c> header.
        /// </summary>
        /// <remarks>
        /// The <see href="https://html.spec.whatwg.org/multipage/browsers.html#ascii-serialisation-of-an-origin">serialization of an origin</see> is <c>scheme://host</c>
        /// followed by <c>:port</c> only for a port that is not the default port of the scheme; the host is lower-case and, when internationalized, in its IDNA (punycode) form.
        /// Only <c>http</c> and <c>https</c> are accepted: a document that delivers reports has one of these schemes, and the opaque origin <c>null</c> is not supported.
        /// A trailing <c>/</c> is accepted and removed; user information, any other path, a query and a fragment are rejected, since they are not part of an origin.
        /// </remarks>
        /// <param name="origin">The origin to convert.</param>
        /// <param name="serialized">When the method returns <see langword="true"/>, the serialized origin; otherwise, <see langword="null"/>.</param>
        /// <returns><see langword="true"/> if <paramref name="origin"/> is an <c>http</c> or <c>https</c> origin; otherwise, <see langword="false"/>.</returns>
        private static bool TrySerializeOrigin(string origin, [NotNullWhen(true)] out string? serialized)
        {
            serialized = null;
            int separator = origin.IndexOf("://", StringComparison.Ordinal);
            if (separator < 0 || origin.Contains('@', StringComparison.Ordinal))
            {
                return false;
            }
            // Only a trailing "/" may follow the host and port
            ReadOnlySpan<char> afterScheme = origin.AsSpan(separator + 3);
            int authorityEnd = afterScheme.IndexOfAny("/?#\\");
            if (authorityEnd >= 0 && !afterScheme[authorityEnd..].TrimEnd().SequenceEqual("/"))
            {
                return false;
            }
            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                return false;
            }

            string host = uri.HostNameType == UriHostNameType.Dns ? uri.IdnHost : uri.Host;
            serialized = uri.IsDefaultPort
                ? $"{uri.Scheme}://{host}"
                : $"{uri.Scheme}://{host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
            return true;
        }
    }
}