using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Leviasan.StructuredFieldValues;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Processes incoming report delivery requests, rejects origins not allowed by the endpoint CORS policy, validates content type and payload limits, parses report envelopes, and dispatches them to registered handlers.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The receiver is mapped for POST only. The framework CORS middleware answers the preflight requests and writes the CORS response headers.
    ///     </para>
    ///     <para>
    ///         A delivery is rejected as a whole only when it cannot be read at all: the body is too large, is not valid JSON or is not an array.
    ///         A malformed report, and the reports that have a handler but are over the limit per request, are left out and the rest is processed,
    ///         since the browser treats any response other than 2xx as a failure of the whole delivery.
    ///     </para>
    ///     <para>
    ///         Every rejection and every left out report is logged as a warning with the endpoint name and counters only, never with the content of a report.
    ///     </para>
    ///     <para>
    ///         Reports of a type without a handler are accepted and ignored, which is also the only sign of a handler whose type is misspelled.
    ///         So the first report of each such type is logged at the information level, for a limited number of types and only when the type is a short token.
    ///     </para>
    /// </remarks>
    /// <param name="name">The name of the reporting endpoint, used in diagnostic messages.</param>
    /// <param name="options">The reporting configuration.</param>
    /// <param name="handlers">The report handlers grouped by report type.</param>
    /// <param name="logger">The logger used to write diagnostic messages.</param>
    internal sealed class ReportReceiver(string name, ReportingEndpointOptions options, IEnumerable<IReportHandler> handlers, ILogger logger)
    {
        /// <summary>
        /// The maximum length of a report type that is announced as having no handler.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private const int MaxAnnouncedTypeLength = 64;
        /// <summary>
        /// The maximum number of report types that are announced as having no handler.
        /// </summary>
        /// <remarks>The type comes from the request, so without the limit a client could write a line to the log with every request and make the set grow without bound.</remarks>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private const int MaxAnnouncedTypes = 20;

        /// <summary>
        /// The name of the reporting endpoint, used in diagnostic messages.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly string _name = name;
        /// <summary>
        /// The reporting configuration options.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ReportingEndpointOptions _options = options;
        /// <summary>
        /// Lookup of report handlers keyed by the request media type they accept, compared case-insensitively.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ILookup<string, IReportHandler> _handlers = handlers.ToLookup(static x => x.MediaType, StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// The logger used to write diagnostic messages.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly ILogger _logger = logger;
        /// <summary>
        /// The CORS policy of the endpoint, or <see langword="null"/> when only same-origin delivery is allowed.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly CorsPolicy? _corsPolicy = options.CreateCorsPolicy();
        /// <summary>
        /// The report types that have been announced as having no handler; also the lock that guards the set.
        /// </summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly HashSet<string> _announcedTypes = [with(StringComparer.Ordinal)];

        /// <summary>
        /// Processes an incoming report delivery, rejects origins that are not allowed, validates content type and
        /// payload size, parses report envelopes, dispatches them to registered handlers, and sets the appropriate HTTP status code.
        /// </summary>
        /// <remarks>
        /// Responds with:
        /// <list type="bullet">
        /// <item><see cref="StatusCodes.Status204NoContent"/> when the reports were processed (including reports of a type without a handler, which are ignored, and a delivery from which malformed reports or reports over the limit per request were left out);</item>
        /// <item><see cref="StatusCodes.Status400BadRequest"/> when the payload is not valid JSON, or is not an array of reports (an object, for a handler-defined media type);</item>
        /// <item><see cref="StatusCodes.Status403Forbidden"/> when the origin is neither the request's own origin nor allowed by the CORS policy;</item>
        /// <item><see cref="StatusCodes.Status413PayloadTooLarge"/> when the body exceeds the size limit;</item>
        /// <item><see cref="StatusCodes.Status415UnsupportedMediaType"/> when the content type is missing, invalid, or neither <see cref="MediaTypeNames.ReportsJson"/> nor a media type declared by a registered <see cref="IReportHandler"/>.</item>
        /// </list>
        /// Handler exceptions are logged and do not change the response status. Responses 400 and 413 are logged as warnings.
        /// </remarks>
        /// <param name="context">The HTTP context associated with the current request.</param>
        /// <returns>A task that represents the asynchronous request-processing operation.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="context"/> parameter is <see langword="null"/>.</exception>
        public async Task HandleAsync(HttpContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // The CORS policy only tells the browser what it may read, so a delivery from an origin that is not allowed is rejected here
            if (!IsOriginAllowed(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            // Validate the request content type and ensure it is supported by a registered handler
            if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out MediaTypeHeaderValue? mediaType) || mediaType.MediaType.Value is null)
            {
                context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                return;
            }
            string media = mediaType.MediaType.Value;
            if (!_handlers.Contains(media))
            {
                context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                return;
            }
            // Validate the request body size against the configured maximum limit
            if (context.Request.ContentLength > _options.MaxRequestBodySize)
            {
                context.Response.StatusCode = RejectTooLarge();
                return;
            }
            // Read the request body into a byte array while enforcing the maximum size limit
            byte[]? body = await ReadBodyAsync(context.Request);
            if (body is null)
            {
                context.Response.StatusCode = RejectTooLarge();
                return;
            }
            // Parse the request body into report envelopes: standard reports for application/reports+json, a single handler-defined object otherwise
            bool custom = !string.Equals(media, MediaTypeNames.ReportsJson, StringComparison.OrdinalIgnoreCase);
            int status = custom ? ParseMediaTypeReports(body, media, out List<ReportEnvelope> reports) : ParseEnvelopeReports(body, out reports);
            if (status != StatusCodes.Status204NoContent)
            {
                context.Response.StatusCode = status;
                return;
            }
            // Dispatch each report envelope to the registered handlers for its type, logging any exceptions without changing the response status
            foreach (ReportEnvelope report in reports)
            {
                IEnumerable<IReportHandler> targets = _handlers[media].Where(x => string.Equals(x.Type, report.Type, StringComparison.Ordinal));
                foreach (IReportHandler handler in targets)
                {
                    try
                    {
                        await handler.HandleAsync(report, context, context.RequestAborted);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
                    {
                        _logger.LogError(ex, "Report handler '{Handler}' failed for report type '{ReportType}'", handler.GetType(), report.Type);
                    }
                }
            }
            // Set the response status code to 204 No Content to indicate successful processing of the reports
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        }
        /// <summary>
        /// Checks the request origin against the CORS policy of the endpoint, using the same comparison as the framework CORS middleware.
        /// </summary>
        /// <param name="request">The HTTP request.</param>
        /// <returns>
        /// <see langword="true"/> when the request has no <c>Origin</c> header, comes from the request's own origin (<see cref="GetRequestOrigin"/>), or comes from an origin allowed by the CORS policy;
        /// otherwise, <see langword="false"/>.
        /// </returns>
        private bool IsOriginAllowed(HttpRequest request)
        {
            string? origin = request.Headers.Origin;
            if (string.IsNullOrEmpty(origin) || (_corsPolicy is not null && (_corsPolicy.AllowAnyOrigin || _corsPolicy.IsOriginAllowed(origin))))
            {
                return true;
            }
            // Browsers also send Origin with same-origin POST requests
            return string.Equals(origin, GetRequestOrigin(request), StringComparison.OrdinalIgnoreCase);
        }
        /// <summary>
        /// Returns the origin of the request in the form in which the browser sends it in the <c>Origin</c> header:
        /// <c>scheme://host</c>, followed by <c>:port</c> only for a port that is not the default port of the scheme.
        /// </summary>
        /// <remarks>
        /// An origin is a (scheme, host, port) tuple (<see href="https://www.rfc-editor.org/rfc/rfc6454#section-5">RFC 6454 §5</see>),
        /// so an <c>https</c> request with <c>Host: example.com:443</c> has the origin <c>https://example.com</c>; an internationalized host is in its IDNA (punycode) form.
        /// Behind a proxy that terminates TLS, the scheme and host are those of the proxied request unless the forwarded headers are applied (<c>UseForwardedHeaders</c>).
        /// </remarks>
        /// <param name="request">The HTTP request.</param>
        /// <returns>The serialized origin of the request.</returns>
        private static string GetRequestOrigin(HttpRequest request)
        {
            HostString host = request.Host;
            bool defaultPort = host.Port switch
            {
                null => true,
                80 => string.Equals(request.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase),
                443 => string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            return $"{request.Scheme}://{(defaultPort ? new HostString(host.Host) : host).ToUriComponent()}";
        }
        /// <summary>
        /// Asynchronously reads the HTTP request body into a byte array while enforcing the configured maximum request body size.
        /// </summary>
        /// <remarks>Reading stops and returns <see langword="null"/> when the accumulated body size exceeds the configured maximum. The read operation observes <see cref="HttpContext.RequestAborted"/>.</remarks>
        /// <param name="request">The HTTP request whose body is read.</param>
        /// <returns>A byte array containing the full request body when the size is within the configured limit; otherwise, <see langword="null"/>.</returns>
        private async Task<byte[]?> ReadBodyAsync(HttpRequest request)
        {
            int read;
            byte[] chunk = new byte[4096];
            using MemoryStream buffer = new();
            int limit = _options.MaxRequestBodySize;
            while ((read = await request.Body.ReadAsync(chunk, request.HttpContext.RequestAborted)) > 0)
            {
                if (buffer.Length + read > limit)
                {
                    return null;
                }
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        /// <summary>
        /// Logs the rejection of a delivery whose body exceeds the size limit.
        /// </summary>
        /// <returns><see cref="StatusCodes.Status413PayloadTooLarge"/>.</returns>
        private int RejectTooLarge()
        {
            _logger.LogWarning("Reporting endpoint '{EndpointName}' rejected a delivery with 413: the body is larger than the limit of {MaxBodySize} bytes", _name, _options.MaxRequestBodySize);
            return StatusCodes.Status413PayloadTooLarge;
        }
        /// <summary>
        /// Logs the rejection of a delivery whose body cannot be read as reports.
        /// </summary>
        /// <param name="reason">The reason of the rejection; a constant text that has no part of the body.</param>
        /// <returns><see cref="StatusCodes.Status400BadRequest"/>.</returns>
        private int RejectMalformed(string reason)
        {
            _logger.LogWarning("Reporting endpoint '{EndpointName}' rejected a delivery with 400: {Reason}", _name, reason);
            return StatusCodes.Status400BadRequest;
        }
        /// <summary>
        /// Parses a <see cref="MediaTypeNames.ReportsJson"/> body (for <see cref="IReportHandler"/>) into the report envelopes to dispatch.
        /// </summary>
        /// <remarks>
        /// A malformed array element is skipped. A report of a type without a handler is left out without reading its body, since it is accepted and ignored.
        /// Of the reports that have a handler, the first ones up to the configured maximum per request are returned and the rest are dropped,
        /// so neither malformed elements nor reports without a handler take the place of a report that can be handled.
        /// Skipped and dropped reports are logged as one warning per delivery; a type without a handler is announced once at the information level.
        /// </remarks>
        /// <param name="body">UTF-8 JSON payload expected to contain an array of report objects.</param>
        /// <param name="reports">When the method returns, contains the report envelopes to dispatch; otherwise contains an empty list.</param>
        /// <returns>An HTTP status code indicating the parse result: 204 for an array (including one whose elements were partly or entirely left out), or 400 for invalid JSON or a payload that is not an array.</returns>
        private int ParseEnvelopeReports(byte[] body, out List<ReportEnvelope> reports)
        {
            reports = [];
            try
            {
                using JsonDocument document = JsonDocument.Parse(SkipUtf8Bom(body));
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                {
                    return RejectMalformed("the body is not a JSON array of reports");
                }
                int dropped = 0;
                int malformed = 0;
                IEnumerable<IReportHandler> handlers = _handlers[MediaTypeNames.ReportsJson];
                foreach (JsonElement item in root.EnumerateArray())
                {
                    if (!TryReadReport(item, out JsonElement type, out JsonElement reportBody))
                    {
                        malformed++;
                    }
                    else if (HasHandler(handlers, type))
                    {
                        if (reports.Count < _options.MaxReportsPerRequest)
                        {
                            reports.Add(new ReportEnvelope(type.GetString()!, GetAge(item), GetString(item, "url"), GetString(item, "user_agent"), reportBody.Clone()));
                        }
                        else
                        {
                            dropped++;
                        }
                    }
                    else
                    {
                        AnnounceUnhandledType(type.GetString()!);
                    }
                }
                if (malformed > 0 || dropped > 0)
                {
                    _logger.LogWarning(
                        "Reporting endpoint '{EndpointName}' processed a delivery partially: {Malformed} malformed reports were skipped and {Dropped} reports over the limit of {MaxReports} per request were dropped",
                        _name, malformed, dropped, _options.MaxReportsPerRequest);
                }
                return StatusCodes.Status204NoContent;
            }
            catch (JsonException)
            {
                return RejectMalformed("the body is not valid JSON");
            }
        }
        /// <summary>
        /// Reads the members that make an element of the delivered array a report.
        /// </summary>
        /// <param name="item">The array element.</param>
        /// <param name="type">When the method returns <see langword="true"/>, the <c>type</c> member: a non-empty string.</param>
        /// <param name="reportBody">When the method returns <see langword="true"/>, the <c>body</c> member: an object or <see langword="null"/>.</param>
        /// <returns>
        /// <see langword="true"/> if the element is an object with a non-empty string <c>type</c> and a <c>body</c> that is an object or <see langword="null"/>;
        /// otherwise, <see langword="false"/>.
        /// </returns>
        private static bool TryReadReport(JsonElement item, out JsonElement type, out JsonElement reportBody)
        {
            type = default;
            reportBody = default;
            return item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("type", out type) && type.ValueKind == JsonValueKind.String && !type.ValueEquals(""u8)
                && item.TryGetProperty("body", out reportBody) && reportBody.ValueKind is (JsonValueKind.Object or JsonValueKind.Null);
        }
        /// <summary>
        /// Logs, once per type and for at most <see cref="MaxAnnouncedTypes"/> types, that the endpoint has no handler for a report type.
        /// </summary>
        /// <remarks>
        /// The type comes from the request and is the only part of a delivery that is written to the log, so it is announced only when it is a short token:
        /// an <see href="https://www.rfc-editor.org/rfc/rfc9651.html#section-3.3.4">RFC 9651 token</see> of at most <see cref="MaxAnnouncedTypeLength"/> characters.
        /// The Reporting API defines a report type as any non-empty string, but every type in use, such as <c>csp-violation</c>, is a token,
        /// and so is any type a handler is likely to declare; anything else is not the misspelled type of a handler and is left out of the log.
        /// </remarks>
        /// <param name="type">The report type as delivered.</param>
        [SuppressMessage("Performance", "CA1873:Avoid potentially expensive logging")]
        private void AnnounceUnhandledType(string type)
        {
            if (type.Length > MaxAnnouncedTypeLength || !StructuredFieldSyntax.IsValidToken(type))
            {
                return;
            }
            bool announce;
            lock (_announcedTypes)
            {
                announce = _announcedTypes.Count < MaxAnnouncedTypes && _announcedTypes.Add(type);
            }
            if (announce)
            {
                _logger.LogInformation("Reporting endpoint '{EndpointName}' has no handler for the report type {ReportType}", _name, type);
            }
        }
        /// <summary>
        /// Determines whether a handler is registered for a report type.
        /// </summary>
        /// <param name="handlers">The handlers of the request media type.</param>
        /// <param name="type">The <c>type</c> member of the report, a JSON string.</param>
        /// <returns><see langword="true"/> if the type of one of the handlers equals the report type, compared ordinally; otherwise, <see langword="false"/>.</returns>
        private static bool HasHandler(IEnumerable<IReportHandler> handlers, JsonElement type)
        {
            foreach (IReportHandler handler in handlers)
            {
                if (type.ValueEquals(handler.Type))
                {
                    return true;
                }
            }
            return false;
        }
        /// <summary>
        /// Reads an optional string member of a JSON object.
        /// </summary>
        /// <param name="element">The JSON object.</param>
        /// <param name="name">The member name.</param>
        /// <returns>The member value, or <see langword="null"/> when the member is absent or is not a string.</returns>
        private static string? GetString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        /// <summary>
        /// Reads the optional <c>age</c> member of a JSON object.
        /// </summary>
        /// <remarks>A number with a fraction or an exponent (for example <c>12.7</c> or <c>1e3</c>) is truncated toward zero.</remarks>
        /// <param name="element">The JSON object.</param>
        /// <returns>The member value in whole milliseconds, or <c>0</c> when the member is absent, is not a number, or is outside the <see cref="long"/> range.</returns>
        private static long GetAge(JsonElement element)
        {
            if (!element.TryGetProperty("age", out JsonElement value) || value.ValueKind != JsonValueKind.Number)
            {
                return 0;
            }
            if (value.TryGetInt64(out long age))
            {
                return age;
            }
            // (double)long.MaxValue is 2^63, which is outside the long range, hence the strict upper bound
            return value.TryGetDouble(out double number) && number >= long.MinValue && number < long.MaxValue ? (long)number : 0;
        }
        /// <summary>
        /// Skips the UTF-8 byte order mark at the start of a JSON payload.
        /// </summary>
        /// <remarks>
        /// A sender must not add a byte order mark to JSON, but a parser may ignore it (<see href="https://www.rfc-editor.org/rfc/rfc8259#section-8.1">RFC 8259 §8.1</see>);
        /// <see cref="JsonDocument"/> rejects it, so it is skipped here.
        /// </remarks>
        /// <param name="body">The UTF-8 JSON payload.</param>
        /// <returns>The payload without a leading byte order mark.</returns>
        private static ReadOnlyMemory<byte> SkipUtf8Bom(byte[] body)
        {
            return body.AsSpan().StartsWith("\uFEFF"u8) ? body.AsMemory(3) : body;
        }
        /// <summary>
        /// Wraps the JSON object delivered with a handler-defined media type into one report envelope per distinct <see cref="IReportHandler"/> report type.
        /// </summary>
        /// <param name="body">UTF-8 JSON payload expected to contain a single JSON object.</param>
        /// <param name="mediaType">The request media type.</param>
        /// <param name="reports">The resulting envelopes, or an empty list when parsing fails.</param>
        /// <returns>204 for a valid payload; otherwise 400.</returns>
        private int ParseMediaTypeReports(byte[] body, string mediaType, out List<ReportEnvelope> reports)
        {
            reports = [];
            try
            {
                using JsonDocument document = JsonDocument.Parse(SkipUtf8Bom(body));
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return RejectMalformed("the body is not a JSON object");
                }
                long age = GetAge(root);
                string? url = GetString(root, "url");
                string? userAgent = GetString(root, "user_agent");
                foreach (string type in _handlers[mediaType].Select(static x => x.Type).Distinct(StringComparer.Ordinal))
                {
                    reports.Add(new ReportEnvelope(type, age, url, userAgent, root.Clone()));
                }
                return StatusCodes.Status204NoContent;
            }
            catch (JsonException)
            {
                return RejectMalformed("the body is not valid JSON");
            }
        }
    }
}