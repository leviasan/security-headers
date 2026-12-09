# security-headers

[![License: MIT](https://img.shields.io/github/license/leviasan/security-headers.svg)](LICENSE)
[![CI](https://github.com/leviasan/security-headers/actions/workflows/ci.yml/badge.svg)](https://github.com/leviasan/security-headers/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/leviasan/security-headers/graph/badge.svg)](https://codecov.io/gh/leviasan/security-headers)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)

Libraries that add HTTP security headers and the related reporting to ASP.NET Core. Each header has its own NuGet package, so an application takes only what it needs.

## Packages

| Package | NuGet | Description |
|---|---|---|
| [Leviasan.SecurityHeaders.Reporting](Leviasan.SecurityHeaders.Reporting/README.md) | [![NuGet](https://img.shields.io/nuget/v/Leviasan.SecurityHeaders.Reporting.svg)](https://www.nuget.org/packages/Leviasan.SecurityHeaders.Reporting) | [W3C Reporting API](https://www.w3.org/TR/2025/WD-reporting-1-20250611): the `Reporting-Endpoints` header and receivers of delivered reports |

Usage and API of a package are described in its README.

## Roadmap

| Header | Purpose | Status |
|---|---|---|
| `Reporting-Endpoints` | Declares where the browser sends reports, and receives them | Available (`Leviasan.SecurityHeaders.Reporting`) |
| `Content-Security-Policy` | Restricts the sources of content to mitigate XSS and injection | Planned |
| `Strict-Transport-Security` (HSTS) | Forces HTTPS for subsequent requests | Planned |
| `Permissions-Policy` | Controls access to browser features and APIs (camera, geolocation, etc.) | Planned |
| `X-Content-Type-Options` | Disables MIME-type sniffing (`nosniff`) | Planned |
| `X-Frame-Options` | Legacy clickjacking protection, superseded by `frame-ancestors` but still useful for old browsers | Planned |
| `Referrer-Policy` | Controls how much referrer information is sent with requests | Planned |
| `Cross-Origin-Opener-Policy` (COOP) | Isolates the browsing context group to mitigate cross-origin attacks (Spectre-class) | Planned |
| `Cross-Origin-Embedder-Policy` (COEP) | Requires opt-in from embedded cross-origin resources, works with COOP for cross-origin isolation | Planned |
| `Cross-Origin-Resource-Policy` (CORP) | Restricts which origins can embed a given resource | Planned |
| `X-XSS-Protection` | Legacy XSS auditor header | Not planned: deprecated by all major browsers, superseded by CSP |
| `Clear-Site-Data` | Clears browsing data (cookies, storage, cache) on logout | Under consideration |

## Repository layout

| Path | Description |
|---|---|
| `Leviasan.SecurityHeaders.<Name>` | The library of a package |
| `Leviasan.SecurityHeaders.<Name>.Tests` | xunit.v3 tests of the package |
| `.github` | CI, release and Dependabot configuration |

## Getting the sources

```powershell
git clone https://github.com/leviasan/security-headers
```

Install the .NET 10 SDK.

## Running the tests

The tests use xunit.v3 on Microsoft.Testing.Platform, enabled by `global.json`.

```powershell
dotnet test --solution security-headers.slnx
```

With code coverage:

```powershell
dotnet test --solution security-headers.slnx --coverage --coverage-output-format cobertura
```

The coverage of every package is kept at 100% (lines and branches).

## Building a NuGet package

```powershell
dotnet pack Leviasan.SecurityHeaders.Reporting -c Release -p:ContinuousIntegrationBuild=true -o artifacts
```

`ContinuousIntegrationBuild=true` makes the build deterministic and normalizes source paths for Source Link. It is enabled automatically on GitHub Actions, but must be passed explicitly for a local pack (for example, a manual first publish). Do not use it for everyday debugging.

## Releases

Every package is versioned and released independently. A release is a tag `<Name>-v<Version>` on `master`, where `<Name>` is the part of the package id after `Leviasan.SecurityHeaders.`, for example:

```powershell
git tag Reporting-v1.0.0
git push origin Reporting-v1.0.0
```

The tag must match `<Version>` of the project. The release workflow publishes only that package. See [CONTRIBUTING.md](CONTRIBUTING.md) for the details and [CHANGELOG.md](CHANGELOG.md) for the history.

## Security

Please report vulnerabilities privately, see [SECURITY.md](SECURITY.md).

## License

See [LICENSE](LICENSE).
