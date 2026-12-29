using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Verifies the behavior documented in the Reporting README.
    /// </summary>
    public sealed class ReadmeBehaviorTests
    {
        private const string Vendor = "application/vnd.example-report+json";

        private sealed class RecordingHandler(string type = "t", string? mediaType = null) : IReportHandler
        {
            public List<ReportEnvelope> Received { get; } = [];

            public string Type => type;

            public string MediaType => mediaType ?? MediaTypeNames.ReportsJson;

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                lock (Received)
                {
                    Received.Add(report);
                }

                return ValueTask.CompletedTask;
            }
        }

        private sealed class ThrowingHandler : IReportHandler
        {
            public string Type => "t";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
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

        private static StringContent Json(string body, string mediaType = "application/reports+json") => new(body, Encoding.UTF8, new MediaTypeHeaderValue(mediaType));

        private static HttpRequestMessage Post(string body, string mediaType = "application/reports+json", string? origin = null)
        {
            HttpRequestMessage request = new(HttpMethod.Post, "/r") { Content = Json(body, mediaType) };
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            return request;
        }

        private const string ValidReport = """[{"type":"t","age":1,"url":"https://e.com/","body":{}}]""";

        [Fact]
        public async Task UnknownReportType_IsAcceptedAndIgnored()
        {
            RecordingHandler handler = new("other");
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(handler.Received);
        }

        [Fact]
        public async Task HandlerException_DoesNotAffectResponseOrOtherHandlers()
        {
            RecordingHandler second = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new ThrowingHandler()).AddHandler(second));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(second.Received);
        }

        [Fact]
        public async Task ReportEnvelope_ExposesDocumentedMembers()
        {
            RecordingHandler handler = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            _ = await client.SendAsync(Post("""[{"type":"t","age":7,"url":"https://e.com/","user_agent":"UA","body":{"a":1}}]"""), TestContext.Current.CancellationToken);

            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal("t", report.Type);
            Assert.Equal(7, report.Age);
            Assert.Equal("https://e.com/", report.Url);
            Assert.Equal("UA", report.UserAgent);
            Assert.Equal(1, report.Body.GetProperty("a").GetInt32());
        }

        [Fact]
        public async Task NullBody_IsAllowed()
        {
            RecordingHandler handler = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post("""[{"type":"t","body":null}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, Assert.Single(handler.Received).Body.ValueKind);
        }

        [Fact]
        public async Task InvalidJson_Returns400()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post("not json"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Theory]
        [InlineData("""{"type":"t"}""")]
        [InlineData("""{"type":"t","body":{}}""")]
        [InlineData("5")]
        [InlineData("")]
        public async Task BodyThatIsNotAnArray_Returns400(string body)
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new RecordingHandler()));
            HttpResponseMessage response = await client.SendAsync(Post(body), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Theory]
        [InlineData("""[{"body":{}}]""")]
        [InlineData("""[{"type":"","body":{}}]""")]
        [InlineData("""[{"type":1,"body":{}}]""")]
        [InlineData("""[{"type":"t","body":5}]""")]
        [InlineData("""[{"type":"t"}]""")]
        [InlineData("[5]")]
        public async Task MalformedReport_IsSkippedAndOtherReportsAreDispatched(string malformed)
        {
            RecordingHandler handler = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));
            string body = "[" + string.Join(',', """{"type":"t","body":{"n":1}}""", malformed.Trim('[', ']'), """{"type":"t","body":{"n":2}}""") + "]";

            HttpResponseMessage response = await client.SendAsync(Post(body), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1, 2 }, handler.Received.Select(static x => x.Body.GetProperty("n").GetInt32()));
        }

        [Fact]
        public async Task OnlyMalformedReports_Returns204WithoutDispatch()
        {
            RecordingHandler handler = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post("""[{"type":"t"},5]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(handler.Received);
        }

        [Fact]
        public async Task OtherContentType_Returns415()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, "application/json"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        [Fact]
        public async Task TooManyReports_DispatchesFirstOnesUpToLimitAndReturns204()
        {
            RecordingHandler handler = new();
            using HttpClient client = await CreateClientAsync(e => e.WithMaxReports(1).AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post("""[{"type":"t","body":{"n":1}},{"type":"t","body":{"n":2}}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(1, Assert.Single(handler.Received).Body.GetProperty("n").GetInt32());
        }

        [Fact]
        public async Task BodyLargerThanLimit_Returns413()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithMaxBodySize(20).AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        [Fact]
        public async Task OriginNotAllowed_Returns403()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://ok.example").AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, origin: "https://evil.example"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Fact]
        public async Task AllowedOrigin_ConfiguredInOtherCase_Returns204()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("HTTPS://OK.example").AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, origin: "https://ok.example"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Theory]
        [InlineData("https://ok.example:443")]
        [InlineData("https://ok.example/")]
        public async Task AllowedOrigin_WithDefaultPortOrTrailingSlash_MatchesBrowserOrigin(string configured)
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins(configured).AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, origin: "https://ok.example"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Fact]
        public void AllowedOrigin_WithPath_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<ArgumentException>(() => services.AddReporting(r => r.AddEndpoint("a", "/r", e => e.WithOrigins("https://ok.example/app").AddHandler(new RecordingHandler()))));
        }

        [Fact]
        public async Task NoOrigin_IsAccepted()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://ok.example").AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Fact]
        public async Task AnyOrigin_WritesWildcardCorsHeader()
        {
            using HttpClient client = await CreateClientAsync(e => e.AllowAnyOrigin().AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, origin: "https://any.example"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task AllowedOrigin_ReflectsOrigin()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://ok.example").AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.SendAsync(Post(ValidReport, origin: "https://ok.example"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://ok.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task Preflight_Returns204WithCorsHeaders()
        {
            using HttpClient client = await CreateClientAsync(e => e.AllowAnyOrigin().AddHandler(new RecordingHandler()));
            using HttpRequestMessage request = new(HttpMethod.Options, "/r");
            request.Headers.Add("Origin", "https://any.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
            Assert.Equal("Content-Type", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Headers")));
        }

        [Fact]
        public async Task OtherMethod_Returns405WithAllowHeader()
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new RecordingHandler()));

            HttpResponseMessage response = await client.GetAsync("/r", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
        }

        [Fact]
        public async Task PlainOptions_Returns405WithAllowHeader()
        {
            using HttpClient client = await CreateClientAsync(e => e.AllowAnyOrigin().AddHandler(new RecordingHandler()));
            using HttpRequestMessage request = new(HttpMethod.Options, "/r");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
        }

        [Fact]
        public async Task CustomMediaType_PassesAgeUrlUserAgentAndBody()
        {
            RecordingHandler handler = new("vendor", Vendor);
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post("""{"age":5,"url":"https://e.com/","user_agent":"UA","x":1}""", Vendor), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal("vendor", report.Type);
            Assert.Equal(5, report.Age);
            Assert.Equal("https://e.com/", report.Url);
            Assert.Equal("UA", report.UserAgent);
            Assert.Equal(1, report.Body.GetProperty("x").GetInt32());
        }

        [Fact]
        public async Task CustomMediaType_WithoutOptionalMembers_UsesDefaults()
        {
            RecordingHandler handler = new("vendor", Vendor);
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            _ = await client.SendAsync(Post("""{"x":1}""", Vendor), TestContext.Current.CancellationToken);

            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal(0, report.Age);
            Assert.Null(report.Url);
            Assert.Null(report.UserAgent);
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("not json")]
        [InlineData("5")]
        public async Task CustomMediaType_NonObjectBody_Returns400(string body)
        {
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(new RecordingHandler("vendor", Vendor)));

            HttpResponseMessage response = await client.SendAsync(Post(body, Vendor), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task CustomMediaType_IsMatchedCaseInsensitively()
        {
            RecordingHandler handler = new("vendor", Vendor);
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(handler));

            HttpResponseMessage response = await client.SendAsync(Post("{}", Vendor.ToUpperInvariant()), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task CustomMediaType_HandlerAndDefaultHandler_AreIsolated()
        {
            RecordingHandler custom = new("t", Vendor);
            RecordingHandler standard = new("t");
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(custom).AddHandler(standard));

            _ = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);
            _ = await client.SendAsync(Post("{}", Vendor), TestContext.Current.CancellationToken);

            _ = Assert.Single(custom.Received);
            _ = Assert.Single(standard.Received);
        }

        [Fact]
        public async Task MultipleHandlersForSameType_AreAllInvokedOncePerReport()
        {
            RecordingHandler a = new();
            RecordingHandler b = new();
            using HttpClient client = await CreateClientAsync(e => e.AddHandler(a).AddHandler(b));

            _ = await client.SendAsync(Post(ValidReport), TestContext.Current.CancellationToken);

            _ = Assert.Single(a.Received);
            _ = Assert.Single(b.Received);
        }

        [Fact]
        public void AddEndpoint_WithoutHandlers_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.ThrowsAny<Exception>(() => services.AddReporting(r => r.AddEndpoint("main", "/r", _ => { })));
        }

        [Fact]
        public void AddEndpoint_DuplicateName_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r =>
            {
                _ = r.AddEndpoint("main", "/a", e => e.AddHandler(new RecordingHandler()));
                _ = r.AddEndpoint("main", "/b", e => e.AddHandler(new RecordingHandler()));
            }));
        }

        [Fact]
        public void AddEndpoint_DuplicatePath_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r =>
            {
                _ = r.AddEndpoint("a", "/r", e => e.AddHandler(new RecordingHandler()));
                _ = r.AddEndpoint("b", "/r", e => e.AddHandler(new RecordingHandler()));
            }));
        }

        [Fact]
        public void AddExternalEndpoint_DuplicateName_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r =>
            {
                _ = r.AddExternalEndpoint("a", "https://x.example/r");
                _ = r.AddExternalEndpoint("a", "https://y.example/r");
            }));
        }

        [Theory]
        [InlineData("Upper")]
        [InlineData("1abc")]
        [InlineData("with space")]
        public void AddExternalEndpoint_InvalidName_Throws(string name)
        {
            ServiceCollection services = new();

            _ = Assert.ThrowsAny<ArgumentException>(() => services.AddReporting(r => r.AddExternalEndpoint(name, "https://x.example/r")));
        }

        [Theory]
        [InlineData("http://x.example/r")]
        [InlineData("file:///c:/r")]
        [InlineData("wss://x.example/r")]
        public void AddExternalEndpoint_UntrustworthyUrl_Throws(string url)
        {
            ServiceCollection services = new();

            _ = Assert.ThrowsAny<ArgumentException>(() => services.AddReporting(r => r.AddExternalEndpoint("a", url)));
        }

        [Theory]
        [InlineData("https://x.example/r")]
        [InlineData("http://localhost/r")]
        [InlineData("http://127.0.0.1/r")]
        [InlineData("http://[::1]/r")]
        [InlineData("http://a.localhost/r")]
        [InlineData("/path")]
        [InlineData("//host/path")]
        public void AddExternalEndpoint_TrustworthyOrRelativeUrl_IsAccepted(string url)
        {
            ServiceCollection services = new();

            _ = services.AddReporting(r => r.AddExternalEndpoint("a", url));
        }

        [Fact]
        public void WithOrigins_WithAllowAnyOrigin_Throws()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r => r.AddEndpoint("a", "/r", e => e.AllowAnyOrigin().WithOrigins("https://x.example").AddHandler(new RecordingHandler()))));
            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r => r.AddEndpoint("a", "/r", e => e.WithOrigins("https://x.example").AllowAnyOrigin().AddHandler(new RecordingHandler()))));
        }
    }
}
