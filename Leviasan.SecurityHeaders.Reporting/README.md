# Leviasan.SecurityHeaders.Reporting

[![NuGet](https://img.shields.io/nuget/v/Leviasan.SecurityHeaders.Reporting.svg)](https://www.nuget.org/packages/Leviasan.SecurityHeaders.Reporting)
[![Downloads](https://img.shields.io/nuget/dt/Leviasan.SecurityHeaders.Reporting.svg)](https://www.nuget.org/packages/Leviasan.SecurityHeaders.Reporting)
[![License: MIT](https://img.shields.io/github/license/leviasan/security-headers.svg)](https://github.com/leviasan/security-headers/blob/master/LICENSE)
[![CI](https://github.com/leviasan/security-headers/actions/workflows/ci.yml/badge.svg)](https://github.com/leviasan/security-headers/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/leviasan/security-headers/graph/badge.svg)](https://codecov.io/gh/leviasan/security-headers)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Reporting API](https://img.shields.io/badge/W3C-Reporting%20API-blue.svg)](https://www.w3.org/TR/2025/WD-reporting-1-20250611)

[Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611) support for ASP.NET Core:
- emits the `Reporting-Endpoints` header (§3.2 The Reporting-Endpoints HTTP Response Header Field)
- receives reports delivered as `application/reports+json` (and, optionally, handler-defined media types) and dispatches them to handlers
- configures each receiving endpoint with its own policy through a fluent builder

## Installation

```
dotnet add package Leviasan.SecurityHeaders.Reporting --version 1.0.0
```

## Namespaces

The public API is in a single namespace, so one `using` is enough for configuration and custom handlers:

```csharp
using Leviasan.SecurityHeaders.Reporting;
```

It contains `ReportingBuilder`, `ReportEndpointBuilder`, `IReportHandler`, `ReportEnvelope`, `MediaTypeNames`, `UriReferenceComparer` and the extension methods (`AddReporting`, `UseReportingEndpoints`, `MapReportReceivers`).

## Quick start

```csharp
using Leviasan.SecurityHeaders.Reporting;

builder.Services.AddReporting(reports =>
{
	reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
		.WithOrigins("https://app.example.com")
		.WithMaxBodySize(32 * 1024)
		.WithMaxReports(20)
		.AddHandler<MyReportHandler>());

	reports.AddEndpoint("public", "/reports/public", endpoint => endpoint
		.AllowAnyOrigin()
		.AddHandler<OtherReportHandler>());

	reports.AddExternalEndpoint("vendor", "https://reports.vendor.example/r");
});

var app = builder.Build();

app.UseReportingEndpoints(); // emits Reporting-Endpoints for all declared endpoints
app.UseRouting();
app.UseCors(); // applies the CORS policy of the endpoints that allow cross-origin delivery
app.MapReportReceivers(); // serves every local endpoint
```

The `Reporting-Endpoints` header produced for the sample above:

```
Reporting-Endpoints: main="/reports/main", public="/reports/public", vendor="https://reports.vendor.example/r"
```

## Why both `UseReportingEndpoints` and `MapReportReceivers`

They solve different problems:

| Call | Purpose |
| --- | --- |
| `UseReportingEndpoints()` | Tells the browser **where** to send reports (the `Reporting-Endpoints` header). Without it the browser cannot resolve an endpoint name and no reports are sent. |
| `MapReportReceivers()` | **Receives** the reports the browser sends. |

Call `UseReportingEndpoints()` early, before middleware that can short-circuit the response, so the header is present on every response (see [Pipeline order](#pipeline-order)).

## Pipeline order

The receivers are routed endpoints: call `MapReportReceivers()` after `UseRouting()`, inside `UseEndpoints` (or directly on `WebApplication`), so the middleware between `UseRouting()` and the endpoints runs for them:

```
Exception Handler
HSTS
HTTPS Redirect
ReportingEndpoints         <-- UseReportingEndpoints()
Static Assets
Routing
CORS (required for cross-origin endpoints) / rate limiting / Authentication / Authorization / Antiforgery
Endpoints                  <-- MapReportReceivers(), then other endpoints
```

- An endpoint with `WithOrigins` or `AllowAnyOrigin` gets its CORS policy as endpoint metadata (`RequireCors`), so `UseCors()` must run between `UseRouting()` and the endpoints; otherwise the framework throws `InvalidOperationException`. Same-origin endpoints do not need it.
- Conventions such as `RequireRateLimiting` take effect only when the corresponding middleware runs between `UseRouting()` and the endpoints.
- The endpoints already have `AllowAnonymous` and `DisableAntiforgery` applied, so authorization and antiforgery middleware do not reject reports. Do not apply `RequireAuthorization()` to the returned builder.
- Place `UseHttpsRedirection()` before routing so that plain-HTTP requests are not processed. Note that a `POST` redirected with `307` is often not resent by the client, so such reports are usually lost; reports sent to the advertised HTTPS endpoint are not affected.
- Call `MapReportReceivers()` once: calling it again registers duplicate endpoints and requests fail with an ambiguous match.

## Endpoints

| Method | Description |
| --- | --- |
| `AddEndpoint(name, path, configure)` | Local endpoint: advertised in the header **and** served at `path`. `configure` is required and must add at least one handler. |
| `AddExternalEndpoint(name, url)` | Advertised in the header only; reports are received by another service. |

- `name` must be a valid RFC 9651 key (lowercase letters, digits, `_ - . *`, starting with a lowercase letter or `*`).
- Absolute URLs must be potentially trustworthy (`https`/`wss`, or a loopback host such as `localhost`, `*.localhost`, `127.0.0.1`, `[::1]`). Relative references (`/path`, `//host/path`) are allowed and resolved by the browser against the response URL. `file:`, browser-specific authenticated schemes and browser-configured trusted origins are intentionally not treated as trustworthy.
- The browser processes the header only on a response from a potentially trustworthy origin (HTTPS or a loopback host); on a plain-HTTP page the header is ignored, so serve the site over HTTPS.
- Endpoint URLs are advertised in ASCII form, since the header value is an RFC 9651 string: the internationalized host of an absolute URL is converted to IDNA (`https://bücher.example/r` → `https://xn--bcher-kva.example/r`), and other non-ASCII characters are percent-encoded as UTF-8 (`/café` → `/caf%C3%A9`; browsers decode a percent-encoded host of `//host/path` before the IDNA conversion).
- Endpoint names must be unique, and so must the paths of local endpoints; duplicates throw `InvalidOperationException`.
- `path` of a local endpoint is advertised in its escaped form and matched against the unescaped request path, ignoring case; sub-paths are not served.
- An empty path (including `null`) throws `ArgumentException`; a path that does not start with `/` throws `ArgumentException` when converted to `PathString`.

### Endpoint policy (`ReportEndpointBuilder`)

| Method | Default | Description |
| --- | --- | --- |
| `WithOrigins(params origins)` | same origin only | Adds origins allowed to deliver reports cross-origin; can be called repeatedly, an empty array adds none. A `null` array or element throws `ArgumentNullException`; an empty, whitespace or `*` element throws `ArgumentException` and no origin of the call is added; after `AllowAnyOrigin()` throws `InvalidOperationException`. See [CORS](#cors). |
| `AllowAnyOrigin()` | | Allows any origin. After `WithOrigins` has added an origin, throws `InvalidOperationException`. |
| `WithMaxBodySize(bytes)` | 65536 | Maximum request body size. Must be positive. |
| `WithMaxReports(count)` | 100 | Maximum number of reports in one request. Must be positive. |
| `SetPreflightMaxAge(maxAge)` | not sent | How long browsers can cache the CORS preflight result (`Access-Control-Max-Age`, in whole seconds). Must be at least one second. See [Preflight caching](#preflight-caching). |
| `AddHandler<T>()` | none | Adds a handler created through dependency injection from the application (root) service provider: one instance per endpoint for the application lifetime, so no scoped constructor dependencies (see [Handler lifetime](#handler-lifetime)). |
| `AddHandler(instance)` | | Adds an existing handler instance. |

### Preflight caching

Browsers deliver reports with `Content-Type: application/reports+json`, which is not a CORS-safelisted content type,
so every cross-origin delivery is preceded by a preflight `OPTIONS` request. `SetPreflightMaxAge` lets the browser cache the preflight result
and roughly halves the number of requests for cross-origin endpoints (same-origin deliveries need no preflight):

```csharp
reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
	.WithOrigins("https://app.example.com")
	.SetPreflightMaxAge(TimeSpan.FromHours(2))
	.AddHandler<MyReportHandler>());
```

- The value becomes the preflight max age of the endpoint's CORS policy; the framework CORS middleware writes the header on a preflight request with an allowed `Origin`.
- Browsers cap the value (Chromium at 2 hours, Firefox at 24 hours); fractional seconds are truncated.

## Handling reports

A handler is attached to an endpoint with `AddHandler` and is invoked for every received report whose `type` equals the handler's `Type`, provided the request `Content-Type` equals the handler's `MediaType` (`application/reports+json` by default).
An endpoint can have several handlers, including several for the same type.

### `IReportHandler`

Implement `IReportHandler` to process reports delivered as `application/reports+json` (the default `MediaType`):

```csharp
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Leviasan.SecurityHeaders.Reporting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

public sealed class CspViolationHandler(ILogger<CspViolationHandler> logger) : IReportHandler
{
	public string Type => "csp-violation";

	public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
	{
		CspViolationBody? body = report.Body.Deserialize<CspViolationBody>(JsonSerializerOptions.Web);
		logger.LogWarning("CSP violation on {Url} (age {Age} ms): {Directive} blocked {BlockedUrl}", report.Url, report.Age, body?.EffectiveDirective, body?.BlockedURL);
		return ValueTask.CompletedTask;
	}
}

public sealed record CspViolationBody(string? EffectiveDirective, string? BlockedURL);

reports.AddEndpoint("csp", "/reports/csp", endpoint => endpoint.AddHandler<CspViolationHandler>());
```

The page then refers to the endpoint by name, for example `Content-Security-Policy: default-src 'self'; report-to csp`.

Reports delivered through `Reporting-Endpoints` include `csp-violation` (CSP `report-to`), `coop` and `coep` (cross-origin opener and embedder policies), `permissions-policy-violation`, `deprecation`, `intervention` and `crash`.
Network Error Logging (`network-error`) is not one of them: browsers configure it only with the legacy `Report-To` header, which this package does not emit.

`ReportEnvelope` exposes:

| Member | Description |
| --- | --- |
| `Type` | The report type (the `type` member of the report). |
| `Age` | Milliseconds between report generation and delivery. A fractional value is truncated toward zero (`12.7` → `12`); `0` if absent, not a number, or outside the `long` range. |
| `Url` | The address of the document that generated the report, if provided. |
| `UserAgent` | The user agent of the reporting client, if provided. |
| `Body` | The raw report body as a `JsonElement`: a JSON object or JSON `null` (`ValueKind == JsonValueKind.Null`), as allowed by the Reporting API. Use `report.Body.Deserialize<T>()` to map it to your own type. |

Behavior:
- A report of a type without a handler is accepted and ignored.
- An exception thrown by a handler is logged (with the handler type and the report type) and does not affect the response or other handlers; an `OperationCanceledException` is rethrown only when the request was aborted, otherwise it is logged like any other exception.
- Handlers run while the request is processed, so keep them fast (queue long work instead of doing it inline).
- `AddHandler<T>()` creates the handler once per endpoint, so it must be safe for concurrent use.

### Handler lifetime

`AddHandler<T>()` creates the handler with `ActivatorUtilities` from the application (root) service provider when `MapReportReceivers()` is called,
and the instance lives as long as the application. Singleton and transient services can be injected into its constructor, scoped services cannot:
with scope validation (enabled by default in the Development environment) the startup fails with `InvalidOperationException`,
otherwise the scoped service is captured for the application lifetime. Resolve scoped services (for example a `DbContext`) per request instead:

```csharp
public sealed class StoringReportHandler : IReportHandler
{
	public string Type => "csp-violation";

	public async ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
	{
		ReportStore store = context.RequestServices.GetRequiredService<ReportStore>(); // scoped
		await store.SaveAsync(report, cancellationToken);
	}
}
```

### Handler-defined media types

Some producers do not use `application/reports+json` and send a JSON object with their own `Content-Type`.
Override `IReportHandler.MediaType` (it defaults to `application/reports+json`) to accept such requests:

```csharp
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Leviasan.SecurityHeaders.Reporting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

public sealed class VendorReportHandler(ILogger<VendorReportHandler> logger) : IReportHandler
{
	public string MediaType => "application/vnd.example-report+json";

	public string Type => "vendor-report";

	public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
	{
		VendorReport? payload = report.Body.Deserialize<VendorReport>();
		logger.LogInformation("Vendor report: {Payload}", payload);
		return ValueTask.CompletedTask;
	}
}

reports.AddEndpoint("vendor-in", "/reports/vendor", endpoint => endpoint.AddHandler<VendorReportHandler>());
```

Processing of a request with a handler-defined media type:
- The body must be a single JSON object. It is passed to the handlers as `ReportEnvelope.Body`.
- `ReportEnvelope.Type` is the handler's `Type`. `Age`, `Url` and `UserAgent` are read from the optional `age` (number, truncated to whole milliseconds), `url` and `user_agent` (string) members of the object; otherwise `0`, `null` and `null`. The object is passed unchanged as `Body`. This is a library convention, not part of the Reporting API.
- Only handlers whose `MediaType` equals the request `Content-Type` (case-insensitive) are invoked, and each handler is invoked once per request.
- If no handler of the endpoint declares the media type, the response is `415`; invalid JSON, or a body that is not an object, gives `400`.
- A handler with a custom `MediaType` does not receive `application/reports+json` requests, and the other way round.

## Utilities

`UriReferenceComparer.Instance` is a public `IEqualityComparer<string>` that compares URI references (absolute or relative) per RFC 3986 §6.2.2.1 using `Uri.Equals`:

- scheme and host are case-insensitive, while path and query stay case-sensitive (`/R` ≠ `/r`, `?a` ≠ `?A`);
- the default port is ignored (`https://example.com:443/r` = `https://example.com/r`), other ports are significant;
- dot-segments are removed (`/a/../r` = `/r`);
- percent-encoding is normalized (`/%7Euser` = `/~user`, `/my%20r` = `/my r`);
- userinfo and fragment are ignored (`https://user@example.com/r#x` = `https://example.com/r`);
- relative references are resolved against a common base and compared the same way; a relative reference never equals an absolute one (`/r` ≠ `https://example.com/r`).

`GetHashCode` is consistent with `Equals`, so the comparer can be used with `HashSet<string>` and `Dictionary<string, T>`.

## Receiving behavior

| Request | Response |
| --- | --- |
| Valid `POST` (`Content-Type: application/reports+json`, JSON array of reports) | `204 No Content`. Reports of a type without a handler are accepted and ignored. |
| Valid `POST` with a media type declared by an `IReportHandler` (JSON object) | `204 No Content`. |
| `OPTIONS` CORS preflight to an endpoint with `WithOrigins` or `AllowAnyOrigin` | `204` from the framework CORS middleware; for an allowed `Origin`, `Access-Control-Allow-Origin`, `Access-Control-Allow-Methods: POST` and `Access-Control-Allow-Headers: Content-Type` are added, and `Access-Control-Max-Age` when `SetPreflightMaxAge` is set; for any other `Origin` no CORS headers are added, so the browser does not send the reports |
| Empty or invalid JSON, not an array, an array element that is not an object, a report without a non-empty string `type`, a report without a `body` member, or a `body` that is neither an object nor `null`; for handler-defined media types, a body that is not a JSON object | `400` |
| `POST` from a cross-origin `Origin` that is not allowed | `403` |
| Any other method, including `OPTIONS` that is not a preflight to a cross-origin endpoint | `405` with `Allow: POST`, produced by routing |
| Body larger than the limit, or more reports than `WithMaxReports` allows | `413` |
| Other `Content-Type` | `415` |

A leading UTF-8 byte order mark in the body is ignored ([RFC 8259 §8.1](https://www.rfc-editor.org/rfc/rfc8259#section-8.1)).

## CORS

The endpoint settings `WithOrigins`, `AllowAnyOrigin` and `SetPreflightMaxAge` are the only CORS configuration.
From them the package builds a framework CORS policy for each cross-origin endpoint (`CorsPolicyBuilder`: the origins, the `POST` method,
the `Content-Type` request header and the preflight max age) and attaches it to the endpoint with `RequireCors`.
The framework CORS middleware answers the preflight and writes the CORS headers, so call `UseCors()` between `UseRouting()` and the endpoints.

`AddReporting` registers the CORS services (`AddCors()`), so no separate `AddCors` or named policy is needed.
The headers follow the framework rules: `Access-Control-Allow-Origin: *` when any origin is allowed, otherwise the request origin is reflected
(with `Vary: Origin` when several origins are allowed).

Requests without `Origin` and same-origin requests are accepted;
cross-origin `POST` requests are accepted only for origins allowed by the policy, others get `403`
(a CORS policy only tells the browser what it may read, so the receiver rejects such requests itself).
Specify origins as the browser sends them, `scheme://host[:port]` without a default port, path or trailing slash: the framework lower-cases them and converts an
internationalized host to punycode, then compares them with the `Origin` header exactly (`https://app.example.com:443` does not match `https://app.example.com`).

Example: reports from another origin:

```csharp
builder.Services.AddReporting(reports => reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
	.WithOrigins("https://app.example.com")
	.SetPreflightMaxAge(TimeSpan.FromHours(2))
	.AddHandler<MyReportHandler>()));

var app = builder.Build();

app.UseHttpsRedirection();
app.UseReportingEndpoints();
app.UseRouting();
app.UseCors(); // applies the endpoint's CORS policy; must be between UseRouting() and the endpoints

app.MapReportReceivers();
```

Common mistakes:

| Mistake | Result |
| --- | --- |
| `UseCors()` missing, or not between `UseRouting()` and the endpoints | Requests to a cross-origin endpoint fail with `InvalidOperationException` ("contains CORS metadata, but a middleware was not found that supports CORS"). |
| Origin specified with a default port, path or trailing slash | It never matches the browser's `Origin`: the preflight gets no CORS headers, so the reports are not sent. |

Same-origin reports need no preflight, so an endpoint without `WithOrigins` or `AllowAnyOrigin` has no CORS policy and needs no `UseCors()`;
a preflight sent to it gets `405`.

A policy applied to the returned builder, for example `.RequireCors("custom")`, replaces the endpoint's policy for the CORS headers and the preflight,
but the `403` check still uses the endpoint's origins.

## Notes

- The collection endpoints are public and anonymous: keep limits small. `MapReportReceivers()` returns a builder that applies
  conventions to every mapped endpoint, for example `.RequireRateLimiting("reports")`.
  Mapped endpoints already have `AllowAnonymous`, `DisableAntiforgery` and `ExcludeFromDescription` applied.
- `MapReportReceivers()` must be called once, after `UseRouting()` (directly on `WebApplication`, or inside `UseEndpoints`).
- Delivery is best effort by design (see the Guarantees section of the specification).
- User-agent-side parts of the specification (reporting observers, delivery scheduling, garbage collection) are out of scope.

## Standards

- [Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611): report format, `application/reports+json`, `Reporting-Endpoints`, delivery.
- [RFC 9651](https://www.rfc-editor.org/rfc/rfc9651) (Structured Field Values): endpoint names and the `Reporting-Endpoints` dictionary.
- [RFC 3986](https://www.rfc-editor.org/rfc/rfc3986): URI references of endpoints.
- [Secure Contexts](https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy): endpoint URLs must be potentially trustworthy.
- [RFC 6454](https://www.rfc-editor.org/rfc/rfc6454): the origin concept; CORS itself is applied by the ASP.NET Core CORS engine.
- [RFC 8259](https://www.rfc-editor.org/rfc/rfc8259): JSON syntax, including the optional UTF-8 BOM.