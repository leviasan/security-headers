using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Represents the configuration options for a reporting endpoint.
    /// </summary>
    internal sealed class ReportingEndpointOptions
    {
        /// <summary>
        /// Represents the wildcard origin value.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        internal const string AnyOrigin = "*";

        /// <summary>
        /// Gets or sets the maximum size of a request body in bytes. The default is 524288 (512 KB).
        /// </summary>
        /// <remarks>
        /// The browser decides how many reports it sends in one request, and a single report can take several kilobytes (a CSP violation report includes the whole policy),
        /// so the default has room for <see cref="MaxReportsPerRequest"/> reports of about 5 KB each.
        /// </remarks>
        public int MaxRequestBodySize { get; set; } = 512 * 1024;
        /// <summary>
        /// Gets or sets the maximum number of reports of a single request that are passed to handlers; the reports that follow are dropped. Malformed reports and reports of a type without a handler do not count. The default is 100.
        /// </summary>
        public int MaxReportsPerRequest { get; set; } = 100;
        /// <summary>
        /// Gets the origins allowed to deliver cross-origin reports. When empty, only same-origin requests are accepted; a single "*" entry allows any origin.
        /// </summary>
        public ISet<string> AllowedOrigins { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Gets or sets how long the result of a CORS preflight request can be cached by the client, or <see langword="null"/> to omit <c>Access-Control-Max-Age</c>.
        /// </summary>
        public TimeSpan? PreflightMaxAge { get; set; }
        /// <summary>
        /// Gets a value indicating whether cross-origin delivery is allowed, that is whether a CORS policy applies to the endpoint.
        /// </summary>
        public bool AllowsCrossOrigin => AllowedOrigins.Count > 0;

        /// <summary>
        /// Configures the framework CORS policy of the endpoint: the allowed origins, the <c>POST</c> method, the <c>Content-Type</c> request header
        /// and the preflight max age truncated to whole seconds.
        /// </summary>
        /// <param name="policy">The policy builder to configure.</param>
        /// <returns>The configured policy builder.</returns>
        public CorsPolicyBuilder ConfigureCorsPolicy(CorsPolicyBuilder policy)
        {
            CorsPolicyBuilder builder = (AllowedOrigins.Contains(AnyOrigin) ? policy.AllowAnyOrigin() : policy.WithOrigins([.. AllowedOrigins]))
                .WithMethods(HttpMethods.Post)
                .WithHeaders(HeaderNames.ContentType);
            // Access-Control-Max-Age is a whole number of seconds, so the fraction is dropped
            return PreflightMaxAge is TimeSpan maxAge ? builder.SetPreflightMaxAge(TimeSpan.FromSeconds((long)maxAge.TotalSeconds)) : builder;
        }
        /// <summary>
        /// Creates the framework CORS policy of the endpoint.
        /// </summary>
        /// <returns>The policy, or <see langword="null"/> when only same-origin delivery is allowed.</returns>
        public CorsPolicy? CreateCorsPolicy() => AllowsCrossOrigin ? ConfigureCorsPolicy(new CorsPolicyBuilder()).Build() : null;
    }
}