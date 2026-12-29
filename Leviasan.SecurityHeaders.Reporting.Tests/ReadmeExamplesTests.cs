using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    /// Verifies that the examples from the Reporting README compile and behave as documented.
    /// </summary>
    public sealed class ReadmeExamplesTests
    {
        private sealed record CspViolationBody(string? EffectiveDirective, string? BlockedURL);

        private sealed record VendorReport([property: JsonPropertyName("message")] string? Message);

        private sealed class CspViolationHandler(ILogger<CspViolationHandler> logger) : IReportHandler
        {
            public string Type => "csp-violation";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                CspViolationBody? body = report.Body.Deserialize<CspViolationBody>(JsonSerializerOptions.Web);
                logger.LogWarning("CSP violation on {Url} (age {Age} ms): {Directive} blocked {BlockedUrl}", report.Url, report.Age, body?.EffectiveDirective, body?.BlockedURL);
                return ValueTask.CompletedTask;
            }
        }

        private sealed record DeprecationBody(string? Id, string? Message);

        private sealed class DeprecationHandler(ILogger<DeprecationHandler> logger) : IReportHandler
        {
            public string Type => "deprecation";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                DeprecationBody? body = report.Body.Deserialize<DeprecationBody>(JsonSerializerOptions.Web);
                logger.LogWarning("Deprecated feature {Id} used on {Url}: {Message}", body?.Id, report.Url, body?.Message);
                return ValueTask.CompletedTask;
            }
        }

        private sealed class VendorReportHandler(ILogger<VendorReportHandler> logger) : IReportHandler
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

        private sealed class MyReportHandler : IReportHandler
        {
            public string Type => "my-report";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        }

        private sealed class OtherReportHandler : IReportHandler
        {
            public string Type => "other-report";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        }

        private sealed class ReportStore(List<ReportEnvelope> sink)
        {
            public Task SaveAsync(ReportEnvelope report, CancellationToken cancellationToken)
            {
                lock (sink)
                {
                    sink.Add(report);
                }
                return Task.CompletedTask;
            }
        }

        private sealed class StoringReportHandler : IReportHandler
        {
            public string Type => "csp-violation";

            public async ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                ReportStore store = context.RequestServices.GetRequiredService<ReportStore>(); // scoped
                await store.SaveAsync(report, cancellationToken);
            }
        }

        public enum CorsPlacement
        {
            BetweenRoutingAndEndpoints,
            Missing,
            BeforeRouting,
        }

        private sealed class ListLoggerProvider(List<string> messages) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new ListLogger(messages);

            public void Dispose() { }

            private sealed class ListLogger(List<string> messages) : ILogger
            {
                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                {
                    lock (messages)
                    {
                        messages.Add(formatter(state, exception));
                    }
                }
            }
        }

        private static async Task<HttpClient> CreateClientAsync(List<string> logs)
        {
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddLogging(b => b.AddProvider(new ListLoggerProvider(logs)));
                    _ = services.AddRouting();
                    // Quick start
                    _ = services.AddReporting(reports =>
                    {
                        _ = reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
                            .WithOrigins("https://app.example.com")
                            .WithMaxBodySize(32 * 1024)
                            .WithMaxReports(20)
                            .AddHandler<MyReportHandler>());

                        _ = reports.AddEndpoint("public", "/reports/public", endpoint => endpoint
                            .AllowAnyOrigin()
                            .AddHandler<OtherReportHandler>());

                        _ = reports.AddExternalEndpoint("vendor", "https://reports.vendor.example/r");

                        // Handling reports
                        _ = reports.AddEndpoint("csp", "/reports/csp", endpoint => endpoint.AddHandler<CspViolationHandler>());

                        // Report types and endpoint names
                        _ = reports.AddEndpoint("default", "/reports/default", endpoint => endpoint.AddHandler<DeprecationHandler>());

                        // Handler-defined media types
                        _ = reports.AddEndpoint("vendor-in", "/reports/vendor", endpoint => endpoint.AddHandler<VendorReportHandler>());
                    });
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseReportingEndpoints();
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(endpoints => endpoints.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync();
            return host.GetTestClient();
        }

        private static StringContent ReportsJson(string body) => new(body, Encoding.UTF8, new MediaTypeHeaderValue(MediaTypeNames.ReportsJson));

        [Fact]
        public async Task QuickStart_EmitsDocumentedReportingEndpointsHeader()
        {
            using HttpClient client = await CreateClientAsync([]);

            HttpResponseMessage response = await client.GetAsync("/", TestContext.Current.CancellationToken);

            Assert.True(response.Headers.TryGetValues("Reporting-Endpoints", out IEnumerable<string>? values));
            string header = Assert.Single(values);
            Assert.StartsWith("main=\"/reports/main\", public=\"/reports/public\", vendor=\"https://reports.vendor.example/r\"", header);
        }

        [Fact]
        public async Task QuickStart_ReceiverAcceptsReportsAtLocalEndpoint()
        {
            using HttpClient client = await CreateClientAsync([]);

            HttpResponseMessage response = await client.PostAsync("/reports/public", ReportsJson("""[{"type":"other-report","age":1,"url":"https://example.com/","body":{}}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        [Fact]
        public async Task QuickStart_ExternalEndpoint_IsNotServedLocally()
        {
            using HttpClient client = await CreateClientAsync([]);

            HttpResponseMessage response = await client.PostAsync("/r", ReportsJson("[]"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task IReportHandlerExample_DeserializesBodyAndLogs()
        {
            List<string> logs = [];
            using HttpClient client = await CreateClientAsync(logs);

            HttpResponseMessage response = await client.PostAsync("/reports/csp", ReportsJson("""[{"type":"csp-violation","age":10,"url":"https://example.com/","user_agent":"UA","body":{"documentURL":"https://example.com/","blockedURL":"https://evil.example/x.js","effectiveDirective":"script-src-elem","disposition":"enforce"}}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Contains("CSP violation on https://example.com/ (age 10 ms): script-src-elem blocked https://evil.example/x.js", logs);
        }

        [Fact]
        public async Task DefaultEndpointExample_IsAdvertisedAndReceivesDeprecationReports()
        {
            List<string> logs = [];
            using HttpClient client = await CreateClientAsync(logs);

            HttpResponseMessage page = await client.GetAsync("/", TestContext.Current.CancellationToken);
            HttpResponseMessage response = await client.PostAsync("/reports/default", ReportsJson("""[{"type":"deprecation","age":27,"url":"https://example.com/","user_agent":"UA","body":{"id":"websql","anticipatedRemoval":"2020-01-01","message":"WebSQL is deprecated and will be removed in Chrome 97 around January 2020","sourceFile":"https://example.com/index.js","lineNumber":1234,"columnNumber":42}}]"""), TestContext.Current.CancellationToken);

            Assert.True(page.Headers.TryGetValues("Reporting-Endpoints", out IEnumerable<string>? values));
            Assert.Contains("default=\"/reports/default\"", Assert.Single(values), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            lock (logs)
            {
                Assert.Contains(logs, static m => m.Contains("Deprecated feature websql used on https://example.com/", StringComparison.Ordinal));
            }
        }

        [Fact]
        public async Task HandlerDefinedMediaTypeExample_ReceivesObjectBody()
        {
            List<string> logs = [];
            using HttpClient client = await CreateClientAsync(logs);
            using StringContent content = new("""{"message":"hello"}""", Encoding.UTF8, new MediaTypeHeaderValue("application/vnd.example-report+json"));

            HttpResponseMessage response = await client.PostAsync("/reports/vendor", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Contains(logs, x => x.StartsWith("Vendor report:", StringComparison.Ordinal) && x.Contains("hello", StringComparison.Ordinal));
        }

        [Fact]
        public async Task HandlerDefinedMediaTypeExample_DoesNotReceiveDefaultMediaType()
        {
            using HttpClient client = await CreateClientAsync([]);

            HttpResponseMessage response = await client.PostAsync("/reports/vendor", ReportsJson("[]"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        [Fact]
        public async Task PreflightCachingExample_WritesMaxAgeForAllowedOrigin()
        {
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(reports =>
                    {
                        _ = reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
                            .WithOrigins("https://app.example.com")
                            .SetPreflightMaxAge(TimeSpan.FromHours(2))
                            .AddHandler<MyReportHandler>());
                    });
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(endpoints => endpoints.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            using HttpClient client = host.GetTestClient();

            using HttpResponseMessage response = await client.SendAsync(Preflight("https://app.example.com"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://app.example.com", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("7200", Assert.Single(response.Headers.GetValues("Access-Control-Max-Age")));
        }

        [Fact]
        public async Task HandlerLifetimeExample_ResolvesScopedServicePerRequestWithScopeValidation()
        {
            List<ReportEnvelope> stored = [];
            using IHost host = new HostBuilder()
                .UseDefaultServiceProvider(o => o.ValidateScopes = o.ValidateOnBuild = true)
                .ConfigureWebHost(web =>
                {
                    _ = web.UseTestServer();
                    _ = web.ConfigureServices(services =>
                    {
                        _ = services.AddRouting();
                        _ = services.AddScoped(_ => new ReportStore(stored));
                        _ = services.AddReporting(reports => reports.AddEndpoint("csp", "/reports/csp", endpoint => endpoint.AddHandler<StoringReportHandler>()));
                    });
                    _ = web.Configure(app =>
                    {
                        _ = app.UseRouting();
                        _ = app.UseCors();
                        _ = app.UseEndpoints(endpoints => endpoints.MapReportReceivers());
                    });
                }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            using HttpClient client = host.GetTestClient();

            HttpResponseMessage response = await client.PostAsync("/reports/csp", ReportsJson("""[{"type":"csp-violation","age":1,"url":"https://example.com/","body":{}}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://example.com/", Assert.Single(stored).Url);
        }

        private const string AppOrigin = "https://app.example.com";
        private const string OtherOrigin = "https://other.example.com";
        private const string MyReport = """[{"type":"my-report","age":0,"url":"https://app.example.com/","body":{}}]""";

        private static HttpRequestMessage Preflight(string origin)
        {
            HttpRequestMessage request = new(HttpMethod.Options, "/reports/main");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "content-type");
            return request;
        }

        private static HttpRequestMessage Post(string origin)
        {
            HttpRequestMessage request = new(HttpMethod.Post, "/reports/main") { Content = ReportsJson(MyReport) };
            request.Headers.Add("Origin", origin);
            return request;
        }

        // Mirrors the CORS example of the README; the recorder is added only to observe the dispatch.
        private static async Task<WebApplication> StartCorsExampleAsync(
            string[] reportOrigins,
            RecordingReportHandler recorder,
            CorsPlacement cors = CorsPlacement.BetweenRoutingAndEndpoints)
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            _ = builder.WebHost.UseTestServer();
            _ = builder.Logging.ClearProviders();

            _ = builder.Services.AddReporting(reports => reports.AddEndpoint("main", "/reports/main", endpoint => endpoint
                .WithOrigins(reportOrigins)
                .SetPreflightMaxAge(TimeSpan.FromHours(2))
                .AddHandler<MyReportHandler>()
                .AddHandler(recorder)));

            WebApplication app = builder.Build();

            _ = app.UseHttpsRedirection();
            _ = app.UseReportingEndpoints();
            if (cors == CorsPlacement.BeforeRouting)
            {
                _ = app.UseCors();
            }
            _ = app.UseRouting();
            if (cors == CorsPlacement.BetweenRoutingAndEndpoints)
            {
                _ = app.UseCors();
            }

            _ = app.MapReportReceivers();

            await app.StartAsync(TestContext.Current.CancellationToken);
            return app;
        }

        private static HttpClient CreateHttpsClient(WebApplication app)
        {
            HttpClient client = app.GetTestClient();
            client.BaseAddress = new Uri("https://localhost/");
            return client;
        }

        [Fact]
        public async Task CorsExample_Preflight_IsAnsweredByEndpointPolicyWithMaxAge()
        {
            RecordingReportHandler recorder = new("my-report");
            await using WebApplication app = await StartCorsExampleAsync([AppOrigin], recorder);
            using HttpClient client = CreateHttpsClient(app);

            using HttpResponseMessage response = await client.SendAsync(Preflight(AppOrigin), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(AppOrigin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
            Assert.Equal("7200", Assert.Single(response.Headers.GetValues("Access-Control-Max-Age")));
            Assert.Empty(recorder.Received);
        }

        [Fact]
        public async Task CorsExample_Post_IsDispatchedWithAllowOriginHeader()
        {
            RecordingReportHandler recorder = new("my-report");
            await using WebApplication app = await StartCorsExampleAsync([AppOrigin], recorder);
            using HttpClient client = CreateHttpsClient(app);

            using HttpResponseMessage response = await client.SendAsync(Post(AppOrigin), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(AppOrigin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            _ = Assert.Single(recorder.Received);
        }

        [Fact]
        public async Task CorsExample_OtherOrigin_PreflightLacksCorsHeadersAndPostGets403()
        {
            RecordingReportHandler recorder = new("my-report");
            await using WebApplication app = await StartCorsExampleAsync([AppOrigin], recorder);
            using HttpClient client = CreateHttpsClient(app);

            using HttpResponseMessage preflight = await client.SendAsync(Preflight(OtherOrigin), TestContext.Current.CancellationToken);
            using HttpResponseMessage post = await client.SendAsync(Post(OtherOrigin), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
            Assert.False(preflight.Headers.Contains("Access-Control-Allow-Origin"));
            Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
            Assert.Empty(recorder.Received);
        }

        [Theory]
        [InlineData(":443")]
        [InlineData("/")]
        public async Task CorsExample_OriginWithDefaultPortOrTrailingSlash_MatchesBrowserOrigin(string suffix)
        {
            RecordingReportHandler recorder = new("my-report");
            await using WebApplication app = await StartCorsExampleAsync([AppOrigin + suffix], recorder);
            using HttpClient client = CreateHttpsClient(app);

            using HttpResponseMessage preflight = await client.SendAsync(Preflight(AppOrigin), TestContext.Current.CancellationToken);
            using HttpResponseMessage post = await client.SendAsync(Post(AppOrigin), TestContext.Current.CancellationToken);

            Assert.Equal(AppOrigin, Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal(HttpStatusCode.NoContent, post.StatusCode);
            _ = Assert.Single(recorder.Received);
        }

        [Theory]
        [InlineData(CorsPlacement.Missing)]
        [InlineData(CorsPlacement.BeforeRouting)]
        public async Task CorsExample_UseCorsMissingOrMisplaced_ThrowsInvalidOperationException(CorsPlacement cors)
        {
            await using WebApplication app = await StartCorsExampleAsync([AppOrigin], new RecordingReportHandler("my-report"), cors);
            using HttpClient client = CreateHttpsClient(app);

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(Post(AppOrigin), TestContext.Current.CancellationToken));

            Assert.Contains("contains CORS metadata, but a middleware was not found that supports CORS", exception.Message);
        }

        [Fact]
        public async Task CorsExample_SameOriginEndpoint_NeedsNoUseCors()
        {
            RecordingReportHandler recorder = new("my-report");
            await using WebApplication app = await StartCorsExampleAsync([], recorder, CorsPlacement.Missing);
            using HttpClient client = CreateHttpsClient(app);

            using HttpResponseMessage response = await client.SendAsync(Post("https://localhost"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(recorder.Received);
        }
    }
}
