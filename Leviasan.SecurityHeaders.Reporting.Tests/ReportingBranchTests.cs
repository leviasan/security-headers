using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Covers the defensive branches of the Reporting package.
    /// </summary>
    public sealed class ReportingBranchTests
    {
        private sealed class UnknownLengthContent : HttpContent
        {
            private readonly byte[] _bytes;

            public UnknownLengthContent(string body, string mediaType)
            {
                _bytes = Encoding.UTF8.GetBytes(body);
                Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes, 0, _bytes.Length);

            protected override bool TryComputeLength(out long length)
            {
                length = -1;
                return false;
            }
        }

        private static async Task<HttpClient> CreateClientAsync(Action<ReportEndpointBuilder> configure)
        {
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(r => r.AddEndpoint("main", "/r", configure));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(e => e.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync();
            return host.GetTestClient();
        }

        private static StringContent Json(string body) => new(body, Encoding.UTF8, new MediaTypeHeaderValue("application/reports+json"));

        [Fact]
        public async Task MissingContentType_Returns415()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            request.Content.Headers.ContentType = null;

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        [Fact]
        public async Task MalformedContentType_Returns415()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = request.Content.Headers.TryAddWithoutValidation("Content-Type", "garbage");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        [Fact]
        public async Task BodyOverLimitWithoutContentLength_Returns413()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithMaxBodySize(20).AddHandler(new NoopReportHandler()));
            UnknownLengthContent content = new("""[{"type":"x","body":{"a":"0123456789012345678901234567890"}}]""", "application/reports+json");
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = content };

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("garbage")]
        [InlineData("file:///")]
        public async Task NonAbsoluteOrHostlessOrigin_Returns403(string origin)
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://ok.example").AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = request.Headers.TryAddWithoutValidation("Origin", origin);

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Fact]
        public async Task AllowedOriginWithNonDefaultPort_IsLowerCasedAndMatchedExactly()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("HTTPS://OK.example:8443").AddHandler(new NoopReportHandler()));
            using HttpRequestMessage allowed = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = allowed.Headers.TryAddWithoutValidation("Origin", "https://ok.example:8443");
            using HttpRequestMessage otherPort = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = otherPort.Headers.TryAddWithoutValidation("Origin", "https://ok.example:9443");

            HttpResponseMessage allowedResponse = await client.SendAsync(allowed, TestContext.Current.CancellationToken);
            HttpResponseMessage otherPortResponse = await client.SendAsync(otherPort, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, allowedResponse.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, otherPortResponse.StatusCode);
        }

        [Theory]
        [InlineData("http://localhost")]
        [InlineData("HTTP://LOCALHOST")]
        public async Task SameOriginIgnoringCase_IsAcceptedWithoutAllowList(string origin)
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = request.Headers.TryAddWithoutValidation("Origin", origin);

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        // An origin is a (scheme, host, port) tuple (RFC 6454 §5): the browser omits the default port of the scheme from Origin.
        [Theory]
        [InlineData("https", "app.example", "https://app.example", HttpStatusCode.NoContent)]
        [InlineData("https", "app.example:443", "https://app.example", HttpStatusCode.NoContent)]
        [InlineData("http", "app.example:80", "http://app.example", HttpStatusCode.NoContent)]
        [InlineData("https", "app.example:8443", "https://app.example:8443", HttpStatusCode.NoContent)]
        [InlineData("https", "app.example:80", "https://app.example:80", HttpStatusCode.NoContent)]
        [InlineData("http", "app.example:443", "http://app.example:443", HttpStatusCode.NoContent)]
        [InlineData("https", "[::1]:443", "https://[::1]", HttpStatusCode.NoContent)]
        [InlineData("https", "bücher.example:443", "https://xn--bcher-kva.example", HttpStatusCode.NoContent)]
        [InlineData("https", "app.example:8443", "https://app.example", HttpStatusCode.Forbidden)]
        [InlineData("https", "app.example:80", "https://app.example", HttpStatusCode.Forbidden)]
        [InlineData("http", "app.example:443", "http://app.example", HttpStatusCode.Forbidden)]
        [InlineData("http", "app.example", "https://app.example", HttpStatusCode.Forbidden)]
        public async Task SameOrigin_IsComparedAsOriginTuple(string scheme, string host, string origin, HttpStatusCode expected)
        {
            using IHost server = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(r => r.AddEndpoint("main", "/r", e => e.AddHandler(new NoopReportHandler())));
                });
                _ = web.Configure(app =>
                {
                    // Stands for the scheme and Host header of the request that reached the application
                    _ = app.Use((context, next) =>
                    {
                        context.Request.Scheme = scheme;
                        context.Request.Host = new HostString(host);
                        return next(context);
                    });
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(e => e.MapReportReceivers());
                });
            }).Build();
            await server.StartAsync(TestContext.Current.CancellationToken);
            using HttpClient client = server.GetTestClient();
            using HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json("[]") };
            _ = request.Headers.TryAddWithoutValidation("Origin", origin);

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(expected, response.StatusCode);
        }

        [Fact]
        public async Task PreflightToSameOriginEndpoint_Returns405WithAllowHeader()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Options, "/r");
            request.Headers.Add("Origin", "https://other.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
            Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        }

        [Fact]
        public async Task SubPath_IsNotServed()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, "/r/extra") { Content = Json("[]") };

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Theory]
        [InlineData("/R")]
        [InlineData("/r")]
        public async Task Path_IsMatchedIgnoringCase(string path)
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new NoopReportHandler()));
            using HttpRequestMessage request = new(HttpMethod.Post, path) { Content = Json("[]") };

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void WithMaxBodySizeAndWithMaxReports_NonPositive_Throw(int value)
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/r", e => e.WithMaxBodySize(value))));
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/r", e => e.WithMaxReports(value))));
        }

        [Fact]
        public void WithOrigins_Wildcard_ThrowsAndSuggestsAllowAnyOrigin()
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/r", e => e.WithOrigins("*").AddHandler(new NoopReportHandler()))));

            Assert.Contains("AllowAnyOrigin", exception.Message);
        }

        [Theory]
        [InlineData("   ")]
        [InlineData(" , ")]
        public async Task ExistingHeaderBlank_IsTreatedAsAbsent(string existing)
        {
            ListLoggerProvider provider = new();

            HttpResponseMessage response = await ReportingTestHost.GetAsync(
                services =>
                {
                    _ = services.AddReporting(r => r.AddExternalEndpoint("main-endpoint", "https://example.com/r"));
                    _ = services.AddLogging(b => b.AddProvider(provider));
                },
                context => context.Response.Headers["Reporting-Endpoints"] = existing);

            Assert.Equal("main-endpoint=\"https://example.com/r\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task ExistingEntryIsInnerList_IsReplacedAndLogsWarning()
        {
            ListLoggerProvider provider = new();

            HttpResponseMessage response = await ReportingTestHost.GetAsync(
                services =>
                {
                    _ = services.AddReporting(r => r.AddExternalEndpoint("main-endpoint", "https://example.com/r"));
                    _ = services.AddLogging(b => b.AddProvider(provider));
                },
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=(\"a\" \"b\")");

            Assert.Equal("main-endpoint=\"https://example.com/r\"", ReportingTestHost.Header(response));
            Assert.Contains(provider.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("is not a string"));
        }

        [Fact]
        public void UriReferenceComparer_NullOnOneSide_AreNotEqual()
        {
            Assert.False(UriReferenceComparer.Instance.Equals(null, "x"));
            Assert.False(UriReferenceComparer.Instance.Equals("x", null));
            Assert.True(UriReferenceComparer.Instance.Equals(null, null));
        }

        [Fact]
        public void UriReferenceComparer_UnresolvableRelativeReference_AreNotEqualToOther()
        {
            Assert.False(UriReferenceComparer.Instance.Equals("http://[", "/a"));
            Assert.False(UriReferenceComparer.Instance.Equals("/a", "http://["));
        }

        [Fact]
        public void UriReferenceComparer_GetHashCode_UnparsableValue_IsStable() => Assert.Equal(UriReferenceComparer.Instance.GetHashCode("http://["), UriReferenceComparer.Instance.GetHashCode("http://["));
    }
}
