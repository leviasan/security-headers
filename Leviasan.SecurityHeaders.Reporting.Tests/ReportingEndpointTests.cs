using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportingEndpointTests
    {
        private static void Declare(string name, string path)
            => new ServiceCollection().AddReporting(r => r.AddExternalEndpoint(name, path));

        private static async Task<string?> HeaderAsync(string name, string path)
        {
            HttpResponseMessage response = await ReportingTestHost.GetAsync(services => services.AddReporting(r => r.AddExternalEndpoint(name, path)));
            return ReportingTestHost.Header(response);
        }

        [Fact]
        public async Task Declare_WhenNameAndUrlAreValid_AdvertisesEndpointWithNormalizedUrl()
            => Assert.Equal("main-endpoint=\"https://example.com/csp-reports\"", await HeaderAsync("main-endpoint", "https://EXAMPLE.com/csp-reports"));

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        public void Declare_WhenNameIsEmptyOrWhiteSpace_ThrowsArgumentException(string name)
            => Assert.Throws<ArgumentException>(() => Declare(name, "https://example.com/csp-reports"));

        [Fact]
        public void Declare_WhenNameIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => Declare(null!, "https://example.com/csp-reports"));

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        public void Declare_WhenUrlIsEmptyOrWhiteSpace_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

        [Fact]
        public void Declare_WhenUrlIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => Declare("main-endpoint", null!));

        [Theory]
        [InlineData("has space")]
        [InlineData("has,comma")]
        [InlineData("has(paren)")]
        [InlineData("Upper")]
        [InlineData("1digit")]
        public void Declare_WhenNameIsNotValidKey_ThrowsArgumentException(string name)
            => Assert.Throws<ArgumentException>(() => Declare(name, "https://example.com/csp-reports"));

        [Theory]
        [InlineData("http://")]
        [InlineData("http:// bad host/")]
        [InlineData("//bad host/r")]
        [InlineData("//[::1/r")]
        [InlineData("//host:99999/r")]
        public void Declare_WhenUrlIsNotAValidUrlReference_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

        [Theory]
        [InlineData("https://user:password@example.com/r")]
        [InlineData("https://user@example.com/r")]
        [InlineData("http://user:password@localhost/r")]
        [InlineData("//user:password@example.com/r")]
        public void Declare_WhenUrlHasUserInformation_ThrowsArgumentException(string url)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

            Assert.Equal("path", exception.ParamName);
            Assert.Contains("user information", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void AddEndpoint_WhenPathHasUserInformation_ThrowsArgumentException()
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("main", "//user:password@example.com/r", e => e.AddHandler(new NoopReportHandler()))));

            Assert.Equal("path", exception.ParamName);
        }

        [Theory]
        [InlineData("/a@b", "/a@b")]
        [InlineData("/r?email=a@b", "/r?email=a@b")]
        [InlineData("https://example.com/a@b", "https://example.com/a@b")]
        public async Task Declare_WhenAtSignIsOutsideAuthority_AdvertisesUrl(string path, string advertised)
            => Assert.Equal($"main-endpoint=\"{advertised}\"", await HeaderAsync("main-endpoint", path));

        [Theory]
        [InlineData("https://example.com/r#f", "https://example.com/r")]
        [InlineData("https://example.com/r#", "https://example.com/r")]
        [InlineData("https://example.com/r?q=1#f", "https://example.com/r?q=1")]
        [InlineData("//example.com/r#f", "//example.com/r")]
        [InlineData("/r#f", "/r")]
        [InlineData("?q=1#f", "?q=1")]
        [InlineData("/звіт#ф", "/%D0%B7%D0%B2%D1%96%D1%82")]
        public async Task Declare_WhenUrlHasFragment_AdvertisesUrlWithoutFragment(string path, string advertised)
            => Assert.Equal($"main-endpoint=\"{advertised}\"", await HeaderAsync("main-endpoint", path));

        [Theory]
        [InlineData("#f")]
        [InlineData("#")]
        public void Declare_WhenUrlIsFragmentOnly_ThrowsArgumentException(string url)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

            Assert.Equal("path", exception.ParamName);
            Assert.Contains("fragment only", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Declare_WhenUrlIsRelative_AdvertisesUnmodifiedUrl()
            => Assert.Equal("main-endpoint=\"/csp-reports\"", await HeaderAsync("main-endpoint", "/csp-reports"));

        // An sf-string (RFC 9651 §3.3.3) may contain only printable ASCII characters; serializing any other character
        // used to throw while the response was starting, which failed every response of the application.
        [Theory]
        [InlineData("/звіт", "/%D0%B7%D0%B2%D1%96%D1%82")]
        [InlineData("/%D0%B7%D0%B2%D1%96%D1%82", "/%D0%B7%D0%B2%D1%96%D1%82")]
        [InlineData("/reports/😀?q=ü", "/reports/%F0%9F%98%80?q=%C3%BC")]
        [InlineData("/my reports", "/my%20reports")]
        [InlineData("/a\u0001b\u007Fc", "/a%01b%7Fc")]
        [InlineData("//приклад.укр/r", "//%D0%BF%D1%80%D0%B8%D0%BA%D0%BB%D0%B0%D0%B4.%D1%83%D0%BA%D1%80/r")]
        [InlineData("https://приклад.укр/r", "https://xn--80aikifvh.xn--j1amh/r")]
        [InlineData("https://ПРИКЛАД.укр:8443/r", "https://xn--80aikifvh.xn--j1amh:8443/r")]
        [InlineData("https://приклад.укр/звіт?q=ü", "https://xn--80aikifvh.xn--j1amh/%D0%B7%D0%B2%D1%96%D1%82?q=%C3%BC")]
        [InlineData("https://example.com/звіт", "https://example.com/%D0%B7%D0%B2%D1%96%D1%82")]
        [InlineData("http://приклад.localhost/r", "http://xn--80aikifvh.localhost/r")]
        [InlineData("http://[::1]:5000/r", "http://[::1]:5000/r")]
        public async Task Declare_WhenUrlHasNonAsciiCharacters_AdvertisesAsciiFormWithoutBreakingResponse(string path, string advertised)
        {
            using HttpResponseMessage response = await ReportingTestHost.GetAsync(services => services.AddReporting(r => r.AddExternalEndpoint("main-endpoint", path)));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal($"main-endpoint=\"{advertised}\"", ReportingTestHost.Header(response));
        }

        // The Reporting API requires the browser to ignore an endpoint whose value is not a valid RFC 3986 URI-reference
        // (https://www.w3.org/TR/reporting-1/#header), so printable ASCII characters that a URI-reference does not allow are percent-encoded too.
        [Theory]
        [InlineData("/a\"b", "/a%22b")]
        [InlineData("/a<b>", "/a%3Cb%3E")]
        [InlineData("/a^b", "/a%5Eb")]
        [InlineData("/a`b", "/a%60b")]
        [InlineData("/a{b}", "/a%7Bb%7D")]
        [InlineData("/a|b", "/a%7Cb")]
        [InlineData("/r?q={x}|y^", "/r?q=%7Bx%7D%7Cy%5E")]
        [InlineData("?q=a b", "?q=a%20b")]
        [InlineData("/%zz", "/%25zz")]
        [InlineData("/100%", "/100%25")]
        [InlineData("/a%2", "/a%252")]
        [InlineData("/%41%2f", "/%41%2f")]
        [InlineData("/a[b]", "/a%5Bb%5D")]
        [InlineData("https://example.com/a[b]", "https://example.com/a%5Bb%5D")]
        [InlineData("//[::1]/a[b]", "//[::1]/a%5Bb%5D")]
        [InlineData("//example.com", "//example.com")]
        [InlineData("/-._~:@!$&'()*+,;=/r?/q", "/-._~:@!$&'()*+,;=/r?/q")]
        public async Task Declare_WhenUrlHasCharactersNotAllowedInUriReference_AdvertisesPercentEncodedUrl(string path, string advertised)
            => Assert.Equal($"main-endpoint=\"{advertised}\"", await HeaderAsync("main-endpoint", path));

        // The URL parser of the browser treats "\" before the query of an http or https URL as "/" (https://url.spec.whatwg.org/#path-state).
        [Theory]
        [InlineData("/a\\b", "/a/b")]
        [InlineData("/r?q=a\\b", "/r?q=a%5Cb")]
        [InlineData("/a\\b?q=c\\d", "/a/b?q=c%5Cd")]
        public async Task Declare_WhenRelativeUrlHasBackslash_AdvertisesSlashBeforeQuery(string path, string advertised)
            => Assert.Equal($"main-endpoint=\"{advertised}\"", await HeaderAsync("main-endpoint", path));

        [Fact]
        public async Task Declare_WhenExistingHeaderHasSameEndpointInUnicodeForm_KeepsExistingValue()
        {
            using HttpResponseMessage response = await ReportingTestHost.GetAsync(
                services => services.AddReporting(r => r.AddExternalEndpoint("main-endpoint", "https://example.com/отчёт")),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"https://example.com/%D0%BE%D1%82%D1%87%D1%91%D1%82\"");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("main-endpoint=\"https://example.com/%D0%BE%D1%82%D1%87%D1%91%D1%82\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task Declare_NormalizesSchemeAndHostToLowercaseButPreservesPathCasing()
            => Assert.Equal("main-endpoint=\"https://example.com/CSP-Reports\"", await HeaderAsync("main-endpoint", "HTTPS://EXAMPLE.com/CSP-Reports"));

        // https://www.w3.org/TR/reporting-1/#process-header (step 4.3) requires the browser to silently
        // drop any endpoint whose origin is not "potentially trustworthy"
        // (https://w3c.github.io/webappsec-secure-contexts/#is-origin-trustworthy). These tests assert
        // that such misconfigurations are rejected eagerly, at declaration time, instead.
        [Theory]
        [InlineData("http://example.com/csp-reports")]
        [InlineData("ws://example.com/csp-reports")]
        [InlineData("http://198.51.100.1/csp-reports")]
        [InlineData("http://[::ffff:127.0.0.1]/csp-reports")]
        [InlineData("http://[::2]/csp-reports")]
        [InlineData("file:///csp-reports")]
        public void Declare_WhenAbsoluteUrlIsNotPotentiallyTrustworthy_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

        [Theory]
        [InlineData("https://example.com/csp-reports")]
        [InlineData("http://localhost:5000/csp-reports")]
        [InlineData("http://LOCALHOST/csp-reports")]
        [InlineData("http://sub.localhost/csp-reports")]
        [InlineData("http://127.0.0.1/csp-reports")]
        [InlineData("http://127.55.0.1/csp-reports")]
        [InlineData("http://[::1]/csp-reports")]
        [InlineData("http://localhost./csp-reports")]
        public void Declare_WhenAbsoluteUrlIsPotentiallyTrustworthy_DoesNotThrow(string url)
            => Declare("main-endpoint", url);

        // Reports are delivered with a fetch POST request (https://www.w3.org/TR/reporting-1/#try-delivery), which fails for any scheme
        // other than http and https: a wss URL is potentially trustworthy, but it would never receive a report.
        [Theory]
        [InlineData("wss://example.com/csp-reports")]
        [InlineData("wss://localhost/csp-reports")]
        [InlineData("ws://localhost/csp-reports")]
        [InlineData("ftp://localhost/csp-reports")]
        public void Declare_WhenAbsoluteUrlCannotReceivePostRequest_ThrowsArgumentException(string url)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

            Assert.Equal("path", exception.ParamName);
            Assert.Contains("https URL", exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("https://[2001:DB8::1]/r", "https://[2001:db8::1]/r")]
        [InlineData("https://[FE80::ABCD]/r", "https://[fe80::abcd]/r")]
        public async Task Declare_WhenHostIsIPv6_NormalizesHost(string input, string expected)
            => Assert.Equal($"main=\"{expected}\"", await HeaderAsync("main", input));

        [Theory]
        [InlineData("https://2001:db8::1/r")]
        [InlineData("https://[2001:db8::1/r")]
        [InlineData("https://2001:db8::1]/r")]
        [InlineData("https://[]/r")]
        public void Declare_WhenIPv6LiteralIsMalformed_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));
    }
}