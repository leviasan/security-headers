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
        public void Declare_WhenUrlIsNotAValidUrlReference_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

        [Fact]
        public async Task Declare_WhenUrlIsRelative_AdvertisesUnmodifiedUrl()
            => Assert.Equal("main-endpoint=\"/csp-reports\"", await HeaderAsync("main-endpoint", "/csp-reports"));

        // An sf-string (RFC 9651 §3.3.3) may contain only printable ASCII characters; serializing any other character
        // used to throw while the response was starting, which failed every response of the application.
        [Theory]
        [InlineData("/звіт", "/%D0%B7%D0%B2%D1%96%D1%82")]
        [InlineData("/%D0%B7%D0%B2%D1%96%D1%82", "/%D0%B7%D0%B2%D1%96%D1%82")]
        [InlineData("/reports/😀?q=ü", "/reports/%F0%9F%98%80?q=%C3%BC")]
        [InlineData("/my reports", "/my reports")]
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
        [InlineData("file:///csp-reports")]
        public void Declare_WhenAbsoluteUrlIsNotPotentiallyTrustworthy_ThrowsArgumentException(string url)
            => Assert.Throws<ArgumentException>(() => Declare("main-endpoint", url));

        [Theory]
        [InlineData("https://example.com/csp-reports")]
        [InlineData("wss://example.com/csp-reports")]
        [InlineData("http://localhost:5000/csp-reports")]
        [InlineData("http://LOCALHOST/csp-reports")]
        [InlineData("http://sub.localhost/csp-reports")]
        [InlineData("http://127.0.0.1/csp-reports")]
        [InlineData("http://127.55.0.1/csp-reports")]
        [InlineData("http://[::1]/csp-reports")]
        [InlineData("http://localhost./csp-reports")]
        public void Declare_WhenAbsoluteUrlIsPotentiallyTrustworthy_DoesNotThrow(string url)
            => Declare("main-endpoint", url);
    }
}