# Leviasan.SecurityHeaders.Reporting

[![NuGet](https://img.shields.io/nuget/v/Leviasan.SecurityHeaders.Reporting.svg)](https://www.nuget.org/packages/Leviasan.SecurityHeaders.Reporting)
[![Downloads](https://img.shields.io/nuget/dt/Leviasan.SecurityHeaders.Reporting.svg)](https://www.nuget.org/packages/Leviasan.SecurityHeaders.Reporting)
[![Reporting API](https://img.shields.io/badge/W3C-Reporting%20API-blue.svg)](https://www.w3.org/TR/2025/WD-reporting-1-20250611)

[Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611) support for ASP.NET Core:
- emits the `Reporting-Endpoints` header (§3.2 The Reporting-Endpoints HTTP Response Header Field)
- receives reports delivered as `application/reports+json` (and, optionally, handler-defined media types) and dispatches them to handlers
- configures each receiving endpoint with its own policy through a fluent builder

## Installation

```
dotnet add package Leviasan.SecurityHeaders.Reporting --version 1.1.0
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
Forwarded Headers          <-- UseForwardedHeaders(), behind a proxy that terminates TLS
Path Base                  <-- UsePathBase(), when the application is not served at the root of the site
Exception Handler
HSTS
HTTPS Redirect
ReportingEndpoints         <-- UseReportingEndpoints()
Static Assets
Routing
CORS (required for cross-origin endpoints) / rate limiting / Authentication / Authorization / Antiforgery
Endpoints                  <-- MapReportReceivers(), then other endpoints
```

- Call `UsePathBase()` before `UseReportingEndpoints()`: the path base is prepended to the advertised path of every local endpoint (see [Path base and route groups](#path-base-and-route-groups)). It is not needed when the server sets the path base itself (an IIS virtual directory).
- An endpoint with `WithOrigins` or `AllowAnyOrigin` gets its CORS policy as endpoint metadata (`RequireCors`), so `UseCors()` must run between `UseRouting()` and the endpoints; otherwise the framework throws `InvalidOperationException`. Same-origin endpoints do not need it.
- Conventions such as `RequireRateLimiting` take effect only when the corresponding middleware runs between `UseRouting()` and the endpoints.
- The endpoints already have `AllowAnonymous` and `DisableAntiforgery` applied, so authorization and antiforgery middleware do not reject reports. Do not apply `RequireAuthorization()` to the returned builder.
- Place `UseHttpsRedirection()` before routing so that plain-HTTP requests are not processed. Note that a `POST` redirected with `307` is often not resent by the client, so such reports are usually lost; reports sent to the advertised HTTPS endpoint are not affected.
- Call `MapReportReceivers()` once: calling it again registers duplicate endpoints and requests fail with an ambiguous match.

### Path base and route groups

A local endpoint is advertised with the path at which it is actually served, so the browser posts to the right place when the application does not live at the root of the site:

- **Path base.** The path base of the request (`HttpRequest.PathBase`: an IIS virtual directory, or `UsePathBase`) is prepended to the path of every local endpoint. An application hosted at `/app` with `AddEndpoint("main", "/reports/main", ...)` advertises `main="/app/reports/main"`. The path base is read when the request enters `UseReportingEndpoints()`, so call `UsePathBase()` before it; a path base set later in the pipeline is not advertised.
- **Route group.** When `MapReportReceivers()` is called on a route group, the prefix of the group (and of the groups that contain it) is prepended too:

  ```csharp
  app.MapGroup("/api").MapReportReceivers(); // main="/api/reports/main"
  ```

  A segment of the prefix can also be a route parameter, for a site where every tenant has its own path:

  ```csharp
  RouteGroupBuilder tenant = app.MapGroup("/{tenant}");
  tenant.MapReportReceivers(); // POST /{tenant}/reports/main
  tenant.MapGet("/dashboard", () => "..."); // GET /{tenant}/dashboard
  ```

  The parameter takes its value from the route values of the current request: the response to `GET /acme/dashboard` advertises `main="/acme/reports/main"`, and the handler reads the tenant from `context.Request.RouteValues["tenant"]`. The value is encoded as a single path segment. A request without that route value (a page outside the group, a static file, a `404`) does not know the path, so the endpoint is left out of the header of its response; map the pages and the receivers in the same group, or at least name the parameter the same. Only a required parameter that fills the whole segment is supported (`{tenant}`, `{tenant:alpha}`): a catch-all, optional or default-valued parameter, or a segment that mixes a parameter with other text (`t-{tenant}`), cannot be advertised, so the endpoint is advertised with its declared path, does not receive reports, and an error is logged with the first response.
- Both are advertised in the escaped form (`MapGroup("/my api")` → `/my%20api/reports/main`) and combine: path base, then the group prefix, then the path of the endpoint (`/app/api/reports/main`).
- External endpoints (`AddExternalEndpoint`) are advertised unchanged, including a relative one such as `/r`.
- A value that other code has already set in `Reporting-Endpoints` is compared with the advertised path, that is with the path base and the group prefix, including the values of its route parameters.

## Endpoints

| Method | Description |
| --- | --- |
| `AddEndpoint(name, path, configure)` | Local endpoint: advertised in the header **and** served at `path`. `configure` is required and must add at least one handler. |
| `AddExternalEndpoint(name, url)` | Advertised in the header only; reports are received by another service. |

- `name` must be a valid RFC 9651 key (lowercase letters, digits, `_ - . *`, starting with a lowercase letter or `*`).
- Absolute URLs must use `https`, or `http` with a loopback host (`localhost`, `*.localhost`, an address in `127.0.0.0/8`, `[::1]`; an IPv4-mapped address such as `[::ffff:127.0.0.1]` is not loopback per Secure Contexts): the specification requires a potentially trustworthy URL, and reports are delivered with an HTTP `POST` request, so a `wss` URL, which is potentially trustworthy but cannot receive a `POST` request, throws `ArgumentException` too. Relative references (`/path`, `//host/path`) are allowed and resolved by the browser against the response URL. `file:`, browser-specific authenticated schemes and browser-configured trusted origins are intentionally not treated as trustworthy.
- The browser processes the header only on a response from a potentially trustworthy origin (HTTPS or a loopback host); on a plain-HTTP page the header is ignored, so serve the site over HTTPS.
- A URL that the browser cannot parse (for example `//bad host/r` or `//host:99999/r`) throws `ArgumentException`.
- User information in a URL (`https://user:password@example.com/r`, `//user:password@example.com/r`) throws `ArgumentException`: the header is sent with every response, so the credentials would be exposed to every visitor.
- The fragment is not advertised (`https://example.com/r#f` → `https://example.com/r`), since the browser does not send it when it delivers reports; a reference that consists of a fragment only (`#f`) throws `ArgumentException`.
- Endpoint URLs are advertised in ASCII form, since the header value is an RFC 9651 string: the internationalized host of an absolute URL is converted to IDNA (`https://bücher.example/r` → `https://xn--bcher-kva.example/r`), and other non-ASCII characters are percent-encoded as UTF-8 (`/café` → `/caf%C3%A9`; browsers decode a percent-encoded host of `//host/path` before the IDNA conversion).
- Endpoint URLs are advertised as valid [RFC 3986](https://www.rfc-editor.org/rfc/rfc3986#section-4.1) URI-references, since the specification requires the browser to ignore an endpoint whose value is not one: characters that a URI-reference does not allow are percent-encoded (`/my reports` → `/my%20reports`, `/a|b` → `/a%7Cb`, likewise ``" < > ^ ` { }`` and `[ ]` outside an IPv6 host), a `%` that does not start a percent-encoded octet is encoded as `%25` (`/100%` → `/100%25`), and a `\` before the query is replaced with `/`, as the browser does (`/a\b` → `/a/b`). The receiving server decodes them to the same path.
- Endpoint names must be unique, and so must the paths of local endpoints; duplicates throw `InvalidOperationException`.
- `path` of a local endpoint is advertised in its escaped form, after the path base of the request and the prefix of the route group in which the receivers are mapped (see [Path base and route groups](#path-base-and-route-groups)), and matched against the unescaped request path, ignoring case; sub-paths are not served.
- An empty path (including `null`) throws `ArgumentException`; a path that does not start with `/` throws `ArgumentException` when converted to `PathString`.
- `path` of a local endpoint must be a literal path that the browser posts to unchanged, so `AddEndpoint` throws `ArgumentException` when the unescaped path contains:
  - `?`, `{` or `}`: the path is mapped as a route template, where `?` is not allowed and `{id}` is a route parameter that matches any segment;
  - `#`: in a URL it starts the fragment (an external endpoint drops it), so it is not accepted as a path character either;
  - an empty segment (`/a//b`, `//reports`): the route template does not allow it, and the browser treats a leading `//` as a host;
  - a `.` or `..` segment (`/a/../r`, `/a/%2E%2E/r`): the browser removes it and posts to another path (`/r`).

### Endpoint policy (`ReportEndpointBuilder`)

| Method | Default | Description |
| --- | --- | --- |
| `WithOrigins(params origins)` | same origin only | Adds origins allowed to deliver reports cross-origin; can be called repeatedly, an empty array adds none. Each origin is converted to the form the browser sends (`HTTPS://App.Example.com:443/` → `https://app.example.com`). A `null` array or element throws `ArgumentNullException`; an empty, whitespace or `*` element, or an element that is not an `http` or `https` origin (with user information, a path, a query or a fragment), throws `ArgumentException` and no origin of the call is added; after `AllowAnyOrigin()` throws `InvalidOperationException`. See [CORS](#cors). |
| `AllowAnyOrigin()` | | Allows any origin. After `WithOrigins` has added an origin, throws `InvalidOperationException`. |
| `WithMaxBodySize(bytes)` | 524288 (512 KB) | Maximum request body size; a larger request gets `413`. Must be positive. See [Limits](#limits). |
| `WithMaxReports(count)` | 100 | Maximum number of reports of one request that are passed to handlers; the reports that follow are dropped and the response is still `204`. Must be positive. See [Limits](#limits). |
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

### Report types and endpoint names

The browser chooses the endpoint of a report by name, and where the name comes from depends on the report type:

| Report types | Endpoint name |
| --- | --- |
| `csp-violation`, `coop`, `coep`, `permissions-policy-violation` | The name you give in the policy header, for example `report-to csp` in `Content-Security-Policy` or `report-to="coop"` in `Cross-Origin-Opener-Policy`. |
| `deprecation`, `intervention`, `crash` | Always `default`: there is no header to name another endpoint. |

So a handler of `deprecation`, `intervention` or `crash` reports receives them only on an endpoint named `default`; on an endpoint with any other name it is never invoked, and nothing is logged, because the browser does not send these reports at all:

```csharp
public sealed class DeprecationHandler(ILogger<DeprecationHandler> logger) : IReportHandler
{
	public string Type => "deprecation";

	public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
	{
		DeprecationBody? body = report.Body.Deserialize<DeprecationBody>(JsonSerializerOptions.Web);
		logger.LogWarning("Deprecated feature {Id} used on {Url}: {Message}", body?.Id, report.Url, body?.Message);
		return ValueTask.CompletedTask;
	}
}

public sealed record DeprecationBody(string? Id, string? Message);

reports.AddEndpoint("default", "/reports/default", endpoint => endpoint.AddHandler<DeprecationHandler>());
```

`default` is not a fallback: reports of the first group are not sent to it unless the policy header names it. The name is defined by the browser (Chromium), not by the Reporting API itself.

`ReportEnvelope` exposes:

| Member | Description |
| --- | --- |
| `Type` | The report type (the `type` member of the report). |
| `Age` | Milliseconds between report generation and delivery. A fractional value is truncated toward zero (`12.7` → `12`); `0` if absent, not a number, or outside the `long` range. |
| `Url` | The address of the document that generated the report, if provided. |
| `UserAgent` | The user agent of the reporting client, if provided. |
| `Body` | The raw report body as a `JsonElement`: a JSON object or JSON `null` (`ValueKind == JsonValueKind.Null`), as allowed by the Reporting API. Use `report.Body.Deserialize<T>()` to map it to your own type. |

Behavior:
- A report of a type without a handler is accepted and ignored. The first report of each such type is logged at the `Information` level (`... has no handler for the report type csp-violation`), so a handler whose `Type` is misspelled (`csp_violation` instead of `csp-violation`) shows up in the log with the first delivery (see [Limits](#limits)).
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
- If no handler of the endpoint declares the media type, the response is `415`; invalid JSON, or a body that is not an object, gives `400` and a warning is logged.
- A handler with a custom `MediaType` does not receive `application/reports+json` requests, and the other way round.

## Utilities

`UriReferenceComparer.Instance` is a public `IEqualityComparer<string>` that compares URI references (absolute or relative) per [RFC 3986 §6.2.2](https://www.rfc-editor.org/rfc/rfc3986#section-6.2.2), using `Uri.Equals` for the normalized values:

- scheme and host are case-insensitive, while path and query stay case-sensitive (`/R` ≠ `/r`, `?a` ≠ `?A`);
- the default port is ignored (`https://example.com:443/r` = `https://example.com/r`), other ports are significant;
- dot-segments are removed, including percent-encoded ones (`/a/../r` = `/a/%2E%2E/r` = `/r`);
- percent-encoding is normalized: the hexadecimal digits are case-insensitive (`/%2f` = `/%2F`), an encoded unreserved character equals the character (`/%7Euser` = `/~user`), and `/my%20r` = `/my r`; an encoded `/` is not a separator (`/a%2Fb` ≠ `/a/b`);
- userinfo and fragment are ignored (`https://user@example.com/r#x` = `https://example.com/r`);
- relative references are equal only when they resolve to the same URI against any base URL, so references of different kinds are never equal (`r` ≠ `/r` ≠ `//host/r`, `?q` ≠ `/?q`: on the page `/a/page` they resolve to `/a/r`, `/r`, `https://host/r`, `/a/page?q` and `/?q`), and `..` segments that go above the base are kept (`../r` ≠ `r`, `a/../../r` = `../r`);
- `\` before the query of a relative reference is `/`, as in the browser (`/a\b` = `/a/b`);
- a relative reference never equals an absolute one (`/r` ≠ `https://example.com/r`); a string that is not a valid reference equals only itself.

`GetHashCode` is consistent with `Equals`, so the comparer can be used with `HashSet<string>` and `Dictionary<string, T>`.

## Receiving behavior

The Reporting API does not define how a server validates a delivery. For the browser only the class of the response matters: `2xx` is a success, `410 Gone` removes the endpoint, and any other status is a failure of the whole delivery. The statuses below are the choice of this package, made by the rules of HTTP ([RFC 9110](https://www.rfc-editor.org/rfc/rfc9110#section-15)); to the browser `400`, `403`, `413` and `415` all mean the same failure.

| Request | Response |
| --- | --- |
| Valid `POST` (`Content-Type: application/reports+json`, JSON array of reports) | `204 No Content`. Reports of a type without a handler are accepted and ignored. |
| `POST` with an array in which some elements are not reports: an element that is not an object, a report without a non-empty string `type`, a report without a `body` member, or a `body` that is neither an object nor `null` | `204 No Content`. Such elements are skipped, the other reports are dispatched, and a warning is logged. |
| `POST` with more reports that have a handler than `WithMaxReports` allows | `204 No Content`. The first such reports up to the limit are dispatched, the rest are dropped, and a warning is logged. |
| Valid `POST` with a media type declared by an `IReportHandler` (JSON object) | `204 No Content`. |
| `OPTIONS` CORS preflight to an endpoint with `WithOrigins` or `AllowAnyOrigin` | `204` from the framework CORS middleware; for an allowed `Origin`, `Access-Control-Allow-Origin`, `Access-Control-Allow-Methods: POST` and `Access-Control-Allow-Headers: Content-Type` are added, and `Access-Control-Max-Age` when `SetPreflightMaxAge` is set; for any other `Origin` no CORS headers are added, so the browser does not send the reports |
| Empty or invalid JSON, or a body that is not an array; for handler-defined media types, a body that is not a JSON object | `400`, and a warning is logged |
| `POST` from a cross-origin `Origin` that is not allowed | `403` |
| Any other method, including `OPTIONS` that is not a preflight to a cross-origin endpoint | `405` with `Allow: POST`, produced by routing |
| Body larger than the limit (`WithMaxBodySize`) | `413`, and a warning is logged |
| Other `Content-Type` | `415` |

A leading UTF-8 byte order mark in the body is ignored ([RFC 8259 §8.1](https://www.rfc-editor.org/rfc/rfc8259#section-8.1)).

### Limits

The browser decides how many reports it puts in one request and treats any response other than `2xx` as a failure of the whole delivery (Chromium then retries it), so the receiver rejects a request only when it cannot read it at all:

- **Body size.** A body larger than `WithMaxBodySize` gets `413`. The default, 512 KB, has room for 100 reports of about 5 KB each: a single report can take several kilobytes, for example a `csp-violation` report includes the whole policy (`originalPolicy`). The body is buffered in memory, so do not raise the limit without a reason, and limit the request rate (see [Notes](#notes)).
- **Number of reports.** `WithMaxReports` limits the reports that are passed to handlers: when a request has more of them, the first ones up to the limit are dispatched and the rest are dropped. Skipped malformed elements and reports of a type without a handler do not count, so they never take the place of a report that can be handled.
- **Malformed reports.** An array element that is not a report is skipped, and the other reports of the request are dispatched. A request that consists of such elements only is answered with `204` too.

How to choose the values:

- `WithMaxReports` limits the work that one request can cause: every report that has a handler is passed to it. The default, 100, equals the size of the report queue of Chromium, which holds at most 100 reports, so an ordinary delivery never has more and there is usually no reason to raise it.
- `WithMaxBodySize` has no such reference value: the size of a report is not limited, it depends on the length of the policy and of the URLs of the site. Watch the log for the `413` warning and raise the limit if it appears for ordinary deliveries.

Everything that is rejected or left out is logged as a warning (category `Leviasan.SecurityHeaders.Reporting.Internal.ReportReceiver`), one message per request: the endpoint name, the reason, and the number of skipped and dropped reports. The content of a report is not logged.

Reports of a type without a handler are accepted and ignored, but this is also the only sign of a handler whose `Type` is misspelled, so the first report of each such type is logged at the `Information` level, once per type for the lifetime of the application. The type is the only part of a delivery that is ever written to the log, and it comes from the request, so there are two limits: at most 20 types per endpoint are announced, and only a type that is an [RFC 9651 token](https://www.rfc-editor.org/rfc/rfc9651.html#section-3.3.4) of up to 64 characters (a letter or `*`, then letters, digits and ``! # $ % & ' * + - . ^ _ ` | ~ : /``), as every report type in use is.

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
The CORS policy compares the `Origin` header with the allowed origins exactly, so `WithOrigins` converts each origin to the form in which the browser sends it
([serialization of an origin](https://html.spec.whatwg.org/multipage/browsers.html#ascii-serialisation-of-an-origin)): the scheme and host are lower-cased,
an internationalized host is converted to punycode, and a default port and a trailing slash are removed
(`HTTPS://App.Example.com:443/` → `https://app.example.com`, `https://bücher.example` → `https://xn--bcher-kva.example`).
A value that is not an `http` or `https` origin throws `ArgumentException`: for example `null`, `app.example.com`, `wss://app.example.com`,
`https://user@app.example.com` or `https://app.example.com/reports` (an origin has no path, query or fragment).

A request is same-origin when its `Origin` equals the origin of the request: the scheme and the `Host` header without the default port of the scheme,
since an origin is a scheme, host and port ([RFC 6454 §5](https://www.rfc-editor.org/rfc/rfc6454#section-5)); an `https` request with `Host: app.example.com:443`
has the origin `https://app.example.com`. Behind a proxy or load balancer that terminates TLS, call `UseForwardedHeaders()` first in the pipeline:
otherwise the scheme of the request is `http`, it does not match the `https` origin that the browser sends, and same-origin reports get `403`.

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
| Origin specified with a path, query, fragment or user information (`https://app.example.com/reports`) | `WithOrigins` throws `ArgumentException`: an origin consists of the scheme, host and port only. A default port and a trailing slash are accepted and removed. |
| A proxy terminates TLS, and `UseForwardedHeaders()` is not called | Same-origin reports get `403`: the scheme of the request is `http`, while the browser sends an `https` `Origin`. |

Same-origin reports need no preflight, so an endpoint without `WithOrigins` or `AllowAnyOrigin` has no CORS policy and needs no `UseCors()`;
a preflight sent to it gets `405`.

A policy applied to the returned builder, for example `.RequireCors("custom")`, replaces the endpoint's policy for the CORS headers and the preflight,
but the `403` check still uses the endpoint's origins.

## Notes

- The collection endpoints are public and anonymous: keep the limits no larger than you need (see [Limits](#limits)) and limit the request rate. `MapReportReceivers()` returns a builder that applies
  conventions to every mapped endpoint, for example `.RequireRateLimiting("reports")`.
  Mapped endpoints already have `AllowAnonymous`, `DisableAntiforgery` and `ExcludeFromDescription` applied.
- `MapReportReceivers()` must be called once, after `UseRouting()` (directly on `WebApplication`, or inside `UseEndpoints`).
- Delivery is best effort by design (see the Guarantees section of the specification).
- User-agent-side parts of the specification (reporting observers, delivery scheduling, garbage collection) are out of scope.

## Standards

- [Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611): report format, `application/reports+json`, `Reporting-Endpoints`, delivery (a `POST` request, and how the browser reads the response status).
- [RFC 9651](https://www.rfc-editor.org/rfc/rfc9651) (Structured Field Values): endpoint names and the `Reporting-Endpoints` dictionary.
- [RFC 3986](https://www.rfc-editor.org/rfc/rfc3986): URI references of endpoints (the advertised value is a valid URI-reference) and their comparison (`UriReferenceComparer`).
- [Secure Contexts](https://www.w3.org/TR/2023/CRD-secure-contexts-20231110/#is-origin-trustworthy): endpoint URLs must be potentially trustworthy (`https`, or a loopback host: `localhost`, `*.localhost`, `127.0.0.0/8`, `::1`).
- [Fetch](https://fetch.spec.whatwg.org/): reports are delivered with a CORS-mode `POST` request, so an endpoint URL must use `https` or `http` (not `wss`), the browser sends `Origin` also to a same-origin endpoint, and a cross-origin endpoint gets a preflight.
- [URL Standard](https://url.spec.whatwg.org/): how the browser parses an endpoint URL (`\` before the query is `/`, dot-segments are removed, a percent-encoded host is decoded).
- [RFC 6454](https://www.rfc-editor.org/rfc/rfc6454) and the [HTML serialization of an origin](https://html.spec.whatwg.org/multipage/browsers.html#ascii-serialisation-of-an-origin): the origins of `WithOrigins` and the same-origin check of the receiver; CORS itself is applied by the ASP.NET Core CORS engine.
- [RFC 8259](https://www.rfc-editor.org/rfc/rfc8259): JSON syntax, including the optional UTF-8 BOM.
- [RFC 9110](https://www.rfc-editor.org/rfc/rfc9110#section-15): the response statuses of the receiver (`204`, `400`, `403`, `405`, `413`, `415`). The Reporting API itself distinguishes only `2xx`, `410` and any other status.