using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Processes incoming report delivery requests, rejects origins not allowed by the endpoint CORS policy, validates content type and payload limits, parses report envelopes, and dispatches them to registered handlers.
    /// </summary>
    /// <remarks>
    /// The receiver is mapped for POST only. The framework CORS middleware answers the preflight requests and writes the CORS response headers.
    /// </remarks>
    /// <param name="options">The reporting configuration.</param>
    /// <param name="handlers">The report handlers grouped by report type.</param>
    /// <param name="logger">The logger used to write diagnostic messages.</param>
    internal sealed class ReportReceiver(ReportingEndpointOptions options, IEnumerable<IReportHandler> handlers, ILogger logger)
    {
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
        /// Processes an incoming report delivery, rejects origins that are not allowed, validates content type and
        /// payload size, parses report envelopes, dispatches them to registered handlers, and sets the appropriate HTTP status code.
        /// </summary>
        /// <remarks>
        /// Responds with:
        /// <list type="bullet">
        /// <item><see cref="StatusCodes.Status204NoContent"/> when the reports were processed (including reports of a type without a handler, which are ignored);</item>
        /// <item><see cref="StatusCodes.Status400BadRequest"/> when the payload is not valid JSON or does not match the expected format;</item>
        /// <item><see cref="StatusCodes.Status403Forbidden"/> when the origin is neither the request's own origin nor allowed by the CORS policy;</item>
        /// <item><see cref="StatusCodes.Status413PayloadTooLarge"/> when the body exceeds the size limit or the report count exceeds the configured maximum;</item>
        /// <item><see cref="StatusCodes.Status415UnsupportedMediaType"/> when the content type is missing, invalid, or neither <see cref="MediaTypeNames.ReportsJson"/> nor a media type declared by a registered <see cref="IReportHandler"/>.</item>
        /// </list>
        /// Handler exceptions are logged and do not change the response status.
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
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            // Read the request body into a byte array while enforcing the maximum size limit
            byte[]? body = await ReadBodyAsync(context.Request);
            if (body is null)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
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
        /// Parses a <see cref="MediaTypeNames.ReportsJson"/> body (for <see cref="IReportHandler"/>) into report envelopes and validates the payload format and size constraints.
        /// </summary>
        /// <param name="body">UTF-8 JSON payload expected to contain an array of report objects.</param>
        /// <param name="reports">When the method returns, contains the parsed report envelopes; otherwise contains an empty list.</param>
        /// <returns>An HTTP status code indicating the parse result: 204 for a valid payload, 400 for invalid JSON or schema violations, or 413 when the report count exceeds the configured limit.</returns>
        private int ParseEnvelopeReports(byte[] body, out List<ReportEnvelope> reports)
        {
            reports = [];
            try
            {
                using JsonDocument document = JsonDocument.Parse(SkipUtf8Bom(body));
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                {
                    return StatusCodes.Status400BadRequest;
                }
                if (root.GetArrayLength() > _options.MaxReportsPerRequest)
                {
                    return StatusCodes.Status413PayloadTooLarge;
                }
                foreach (JsonElement item in root.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String || type.ValueEquals(""u8)
                        || !item.TryGetProperty("body", out JsonElement reportBody) || reportBody.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
                    {
                        return StatusCodes.Status400BadRequest;
                    }
                    reports.Add(new ReportEnvelope(type.GetString()!, GetAge(item), GetString(item, "url"), GetString(item, "user_agent"), reportBody.Clone()));
                }
                return StatusCodes.Status204NoContent;
            }
            catch (JsonException)
            {
                return StatusCodes.Status400BadRequest;
            }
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
                    return StatusCodes.Status400BadRequest;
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
                return StatusCodes.Status400BadRequest;
            }
        }
    }
}