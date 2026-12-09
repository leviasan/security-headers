# Changelog

All notable changes to this repository are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and each package adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

Packages are versioned and released independently. A release is tagged `<Name>-v<Version>`, where `<Name>` is the part of the package id after `Leviasan.SecurityHeaders.` (for example, `Reporting-v1.0.0`).
Changes are grouped by package, newest version first.

## Leviasan.SecurityHeaders.Reporting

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

[Reporting 1.0.0]: https://github.com/leviasan/security-headers/releases/tag/Reporting-v1.0.0