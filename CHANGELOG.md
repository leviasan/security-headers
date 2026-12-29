# Changelog

All notable changes to this repository are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and each package adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Packages are versioned and released independently. A release is tagged `<Name>-v<Version>`, where `<Name>` is the part of the package id after `Leviasan.SecurityHeaders.` (for example, `Reporting-v1.0.0`).
Changes are grouped by package, newest version first.

## Leviasan.SecurityHeaders.Reporting

### [1.1.0] - 2026-12-29

#### Added
- The receiver logs a warning for every delivery that it rejects with `400` or `413` and for every delivery from which reports were left out (skipped as malformed or dropped over the limit): the endpoint name, the reason and the counters, one message per request. The content of a report is not logged. Previously these cases were not logged at all.
- The receiver logs the first report of each type without a handler at the information level (once per type, at most 20 types per endpoint, and only a type that is an RFC 9651 token of up to 64 characters). Such reports are still accepted and ignored; the message shows a handler whose `Type` is misspelled.

#### Fixed
- `UseReportingEndpoints` advertises a local endpoint with the path at which it is served. Previously the declared path was advertised as is, so the browser posted to another path and the reports were lost with `404` when:
  - the application has a path base (an IIS virtual directory, `UsePathBase`): an application at `/app` advertised `/reports/main` instead of `/app/reports/main`. The path base of the request is now prepended; it is read when the request enters `UseReportingEndpoints`, so `UsePathBase` must be called before it;
  - `MapReportReceivers` is called on a route group: `MapGroup("/api").MapReportReceivers()` served `/api/reports/main` and advertised `/reports/main`. The prefix of the group is now prepended. A route parameter of the prefix (`MapGroup("/{tenant}")`) takes its value from the route values of the current request, and the endpoint is left out of the header of a response whose request has no such value. A prefix with a catch-all, optional or default-valued parameter, or with a segment that mixes a parameter with other text, cannot be advertised: the declared path is advertised, as before, and an error is logged.

#### Changed
- The receiver no longer rejects a whole delivery because of a part of it. The browser treats any response other than `2xx` as a failure of the whole delivery and may retry it, so one element lost all the reports of the request:
  - a malformed array element (not an object, without a non-empty string `type`, without a `body` member, or with a `body` that is neither an object nor `null`) is skipped, and the other reports are dispatched; the response is `204`. Previously the request got `400` and no report was dispatched;
  - `WithMaxReports` limits the reports that are passed to handlers: when a request has more of them, the first ones up to the limit are dispatched and the rest are dropped; the response is `204`. Previously the limit applied to all the elements of the array, and a request over it got `413` and no report was dispatched. Skipped malformed elements and reports of a type without a handler do not count toward the limit; the body of a report without a handler is no longer copied.

  A body that is not valid JSON or is not an array still gets `400`, and a body larger than `WithMaxBodySize` still gets `413`.
- The default `WithMaxBodySize` is 524288 bytes (512 KB) instead of 65536. The old default did not fit the default 100 reports per request: a single report can take several kilobytes (a `csp-violation` report includes the whole policy), so an ordinary delivery got `413`.
- Update NuGet dependencies to the latest versions, including `Leviasan.StructuredFieldValues` 1.2.0.
- README: document that `deprecation`, `intervention` and `crash` reports are delivered only to an endpoint named `default`.

### [1.0.1] - 2026-12-11

#### Fixed
- `AddEndpoint` throws `ArgumentException` for a local path that the browser and the route resolve differently. Previously such a path was accepted, and then:
  - `?` (`/reports?x=1`) made `MapReportReceivers` fail with `RoutePatternException`;
  - `{` or `}` (`/{id}`) created a route parameter, so reports were received on any single-segment path;
  - a `.` or `..` segment (`/a/../r`) was advertised as is, the browser posted to the resolved path (`/r`), and the reports were lost with `404`;
  - an empty segment (`/a//b`) made `MapReportReceivers` fail, and a leading `//` was taken by the browser as a host.

- The check applies to the unescaped path, so percent-encoded forms (`/%7Bid%7D`, `/a/%2E%2E/r`) are rejected too.
- `AddEndpoint` throws `ArgumentException` for a local path with `#` (`/reports#f`, `/reports%23f`). Previously `#` was served as a literal path character (advertised as `/reports%23f`), while the same value of an external endpoint is a fragment.
- `AddEndpoint` and `AddExternalEndpoint` throw `ArgumentException` for a URL with user information (`https://user:password@example.com/r`, `//user:password@example.com/r`). Previously the credentials were advertised in the header of every response.
- `AddExternalEndpoint` throws `ArgumentException` for a network-path reference that the browser cannot parse (`//bad host/r`, `//host:99999/r`). Previously it was advertised, and the browser ignored the endpoint.
- `AddExternalEndpoint` advertises a valid RFC 3986 URI-reference. Previously the printable ASCII characters that a URI-reference does not allow were advertised unchanged in a relative reference (`/my reports`, `/a|b`) and as `[` and `]` in the path of an absolute URL, while the Reporting API requires the browser to ignore an endpoint whose value is not a valid URI-reference, so a browser that follows the specification lost the reports. Now:
  - a space, ``" < > ^ ` { | }``, and `[` and `]` outside an IPv6 host are percent-encoded (`/my reports` → `/my%20reports`, `https://example.com/a[b]` → `https://example.com/a%5Bb%5D`);
  - a `%` that does not start a percent-encoded octet is encoded as `%25` (`/100%` → `/100%25`), as it already was in an absolute URL;
  - a `\` before the query is replaced with `/` (`/a\b` → `/a/b`), as the browser does for an `http` or `https` URL; after the query it is percent-encoded.
- `WithOrigins` converts an origin to the form in which the browser sends it in the `Origin` header: the scheme and host are lower-cased, an internationalized host is converted to punycode, and a default port and a trailing slash are removed (`https://app.example.com:443/` → `https://app.example.com`, `https://bücher.example` → `https://xn--bcher-kva.example`). Previously such an origin never matched the `Origin` header: the preflight got no CORS headers, a delivery got `403`, and the reports were lost.
- `UriReferenceComparer` follows RFC 3986 §6.2.2, as documented:
  - the hexadecimal digits of a percent-encoded octet are case-insensitive (`https://example.com/%2f` equals `https://example.com/%2F`; previously they were different), and a percent-encoded dot-segment is removed (`/a/%2E%2E/r` equals `/r`);
  - relative references of different kinds are different (`r` and `/r`, `?q=1` and `/?q=1`), and `..` segments that go above the base are kept (`../r` and `r` are different, `a/../../r` equals `../r`); previously they were resolved against a base at the root, so such references were equal although they resolve to different URLs on the page `/a/page`.
- `UseReportingEndpoints` uses the comparer only to decide whether to log a conflict with an existing `Reporting-Endpoints` value; the existing value is kept in either case.
- The receiver accepts a same-origin delivery whose `Host` header has the default port of the scheme (`Host: app.example.com:443` with `Origin: https://app.example.com`), since an origin is a scheme, host and port (RFC 6454 §5). Previously `Origin` was compared with `scheme://host[:port]` as a string, so such a delivery got `403` unless its origin was allowed with `WithOrigins`.

#### Changed
- The fragment of an endpoint URL is not advertised (`https://example.com/r#f` → `https://example.com/r`), since the browser does not send it when it delivers reports. A reference that consists of a fragment only (`#f`) throws `ArgumentException`.
- `AddExternalEndpoint` throws `ArgumentException` for an absolute URL other than `https`, or `http` with a loopback host (`wss://example.com/r`, `ws://localhost/r`). Previously a `wss` URL and a URL of any scheme with a loopback host were accepted as potentially trustworthy, but reports are delivered with a fetch `POST` request, which fails for these schemes, so the endpoint never received a report. After the update, such a configuration fails at startup instead of losing the reports.
- `AddExternalEndpoint` throws `ArgumentException` for an `http` URL whose host is an IPv4-mapped IPv6 address (`http://[::ffff:127.0.0.1]/r`). Previously `IPAddress.IsLoopback` accepted it as loopback, while Secure Contexts treats only `127.0.0.0/8`, `::1` and `localhost` as loopback, so the browser ignored the endpoint.
- `WithOrigins` throws `ArgumentException` for a value that is not an `http` or `https` origin, including one with user information, a path, a query or a fragment (`null`, `app.example.com`, `wss://app.example.com`, `https://app.example.com/reports`). Previously such a value was accepted and never matched the `Origin` header. After the update, such a configuration fails at startup instead of losing the reports.

### [1.0.0] - 2026-12-09

#### Added
- Support for the [W3C Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611) in ASP.NET Core.
- Fluent configuration through `AddReporting`: local endpoints (`AddEndpoint`, advertised and served) and external endpoints (`AddExternalEndpoint`, advertised only).
- `UseReportingEndpoints` middleware that emits the `Reporting-Endpoints` header (an RFC 9651 dictionary of strings) and merges it with a value that is already present. Endpoint names are validated as RFC 9651 keys, absolute URLs must be potentially trustworthy, and URLs are advertised in ASCII form (IDNA host, percent-encoded non-ASCII characters).
- `MapReportReceivers` that maps every local endpoint as a `POST` route. It receives reports delivered as `application/reports+json` and, optionally, a handler-defined media type, and dispatches them to `IReportHandler` implementations by report type. Reports of a type without a handler are ignored.
- Per-endpoint policy through `ReportEndpointBuilder`: `WithOrigins`, `AllowAnyOrigin`, `SetPreflightMaxAge`, `WithMaxBodySize`, `WithMaxReports`, `AddHandler`.
- Cross-origin delivery is governed by the framework CORS middleware: the endpoint settings build a CORS policy (the allowed origins, `POST`, the `Content-Type` header, the preflight max age) applied with `RequireCors`. The receiver also rejects a delivery from an origin that is not allowed with `403`.
- Response codes `204`, `400`, `403`, `413` and `415` for processed, malformed, forbidden, oversized and unsupported deliveries; other methods get `405` from routing.
- `ReportEnvelope`, `MediaTypeNames` and `UriReferenceComparer` public types.
- XML documentation shipped with the package.
- Source Link and symbol package (`.snupkg`) for debugging.
- Tests with 100% line and branch coverage, including a test for every example in the package README.

[Reporting 1.1.0]: https://github.com/leviasan/security-headers/releases/tag/Reporting-v1.1.0
[Reporting 1.0.1]: https://github.com/leviasan/security-headers/releases/tag/Reporting-v1.0.1
[Reporting 1.0.0]: https://github.com/leviasan/security-headers/releases/tag/Reporting-v1.0.0