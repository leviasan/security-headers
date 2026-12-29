using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportReceiverTests
    {
        private sealed class RecordingHandler : IReportHandler
        {
            public static List<ReportEnvelope> Received { get; } = [];
            public string Type => "csp-violation";
            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                lock (Received)
                {
                    Received.Add(report);
                }

                return ValueTask.CompletedTask;
            }
        }

        private static async Task<HttpClient> CreateClientAsync(Action<ReportEndpointBuilder>? configure = null, Action<IEndpointConventionBuilder>? conventions = null, bool addCors = false)
        {
            RecordingHandler.Received.Clear();
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    if (addCors)
                    {
                        _ = services.AddCors(o => o.AddPolicy("p", p => p.WithOrigins("https://good.example").WithMethods("POST").WithHeaders("Content-Type")));
                    }

                    _ = services.AddReporting(reports => reports.AddEndpoint("reports", "/reports", e =>
                    {
                        _ = e.AddHandler<RecordingHandler>();
                        configure?.Invoke(e);
                    }));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(e =>
                    {
                        IEndpointConventionBuilder builder = e.MapReportReceivers();
                        conventions?.Invoke(builder);
                    });
                });
            }).Build();
            await host.StartAsync();
            return host.GetTestClient();
        }

        private static StringContent Json(string body, string mediaType = "application/reports+json")
            => new(body, Encoding.UTF8, new MediaTypeHeaderValue(mediaType));

        private const string ValidBody = """[{"type":"csp-violation","age":10,"url":"https://example.com/","user_agent":"UA","body":{"blockedURL":"inline"}}]""";

        [Fact]
        public async Task Post_WhenValid_Returns204AndDispatches()
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json(ValidBody), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(RecordingHandler.Received);
            Assert.Equal(10, report.Age);
            Assert.Equal("https://example.com/", report.Url);
            Assert.Equal("inline", report.Body.GetProperty("blockedURL").GetString());
        }

        [Fact]
        public async Task Post_WhenBodyIsNull_Returns204AndDispatches()
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""[{"type":"csp-violation","body":null}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(RecordingHandler.Received);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, report.Body.ValueKind);
        }

        [Fact]
        public async Task Post_WhenWrongContentType_Returns415()
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json(ValidBody, "application/json"), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        [Theory]
        [InlineData("""{"type":"","body":{}}""")]
        [InlineData("1")]
        [InlineData("null")]
        public async Task Post_WhenRootNotArray_Returns400(string payload)
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json(payload), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(RecordingHandler.Received);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("not json")]
        public async Task Post_WhenInvalidPayload_Returns400(string payload)
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json(payload), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(RecordingHandler.Received);
        }

        [Theory]
        [InlineData("""[{"type":"","body":{}}]""")]
        [InlineData("""[{"age":1,"body":{}}]""")]
        [InlineData("""[{"type":"csp-violation"}]""")]
        public async Task Post_WhenReportIsMalformed_Returns204WithoutDispatch(string payload)
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json(payload), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(RecordingHandler.Received);
        }

        [Fact]
        public async Task Post_WhenBodyTooLarge_Returns413()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithMaxBodySize(10));

            HttpResponseMessage response = await client.PostAsync("/reports", Json(ValidBody), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        [Fact]
        public async Task Post_WhenTooManyReports_DispatchesUpToLimitAndReturns204()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithMaxReports(1));
            string body = "[" + string.Join(',', ValidBody.Trim('[', ']'), ValidBody.Trim('[', ']')) + "]";

            HttpResponseMessage response = await client.PostAsync("/reports", Json(body), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(RecordingHandler.Received);
        }

        [Fact]
        public async Task Post_WhenUnknownType_Returns204WithoutDispatch()
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""[{"type":"other","body":{}}]"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(RecordingHandler.Received);
        }

        [Fact]
        public async Task Get_Returns405WithAllowHeader()
        {
            using HttpClient client = await CreateClientAsync();

            HttpResponseMessage response = await client.GetAsync("/reports", TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
        }

        [Fact]
        public async Task Options_WhenCrossOriginAndAnyAllowed_ReturnsCorsHeaders()
        {
            using HttpClient client = await CreateClientAsync(e => e.AllowAnyOrigin());
            using HttpRequestMessage request = new(HttpMethod.Options, "/reports");
            request.Headers.Add("Origin", "https://other.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
        }

        [Theory]
        [InlineData("HTTPS://Other.Example")]
        [InlineData("https://other.example")]
        public async Task Post_WhenConfiguredOriginDiffersOnlyByCase_Returns204(string configured)
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins(configured));
            using HttpRequestMessage request = new(HttpMethod.Post, "/reports");
            request.Headers.Add("Origin", "https://other.example");
            request.Content = new StringContent("[]", Encoding.UTF8, "application/reports+json");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://other.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task Post_WhenNoOriginsConfiguredAndCrossOrigin_Returns403()
        {
            using HttpClient client = await CreateClientAsync();
            using HttpRequestMessage request = new(HttpMethod.Post, "/reports");
            request.Headers.Add("Origin", "https://other.example");
            request.Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/reports+json");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        [Fact]
        public void WithOrigins_WhenCombinedWithAllowAnyOrigin_Throws()
        {
            _ = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/a", e => e.AllowAnyOrigin().WithOrigins("https://x.example"))));
            _ = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/a", e => e.WithOrigins("https://x.example").AllowAnyOrigin())));
        }

        [Fact]
        public async Task Post_WhenOriginAllowed_WritesFrameworkCorsHeaders()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://good.example"));
            using HttpRequestMessage request = new(HttpMethod.Post, "/reports") { Content = Json(ValidBody) };
            request.Headers.Add("Origin", "https://good.example");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://good.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            _ = Assert.Single(RecordingHandler.Received);
        }

        [Fact]
        public async Task Post_WhenOriginNotAllowed_Returns403WithoutDispatch()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://good.example"));
            using HttpRequestMessage request = new(HttpMethod.Post, "/reports") { Content = Json(ValidBody) };
            request.Headers.Add("Origin", "https://bad.example");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Empty(RecordingHandler.Received);
        }

        [Fact]
        public async Task Preflight_WhenOriginAllowed_IsAnsweredByFramework()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://good.example"));
            using HttpRequestMessage request = new(HttpMethod.Options, "/reports");
            request.Headers.Add("Origin", "https://good.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://good.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WithoutUseCors_ThrowsOnlyWhenCrossOriginIsAllowed(bool crossOrigin)
        {
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(reports => reports.AddEndpoint("reports", "/reports", e =>
                    {
                        _ = e.AddHandler<NoopReportHandler>();
                        if (crossOrigin)
                        {
                            _ = e.WithOrigins("https://good.example");
                        }
                    }));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(e => e.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            using HttpClient client = host.GetTestClient();

            Task<HttpResponseMessage> send = client.PostAsync("/reports", Json(ValidBody), TestContext.Current.CancellationToken);

            if (crossOrigin)
            {
                InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => send);
                Assert.Contains("UseCors", exception.Message, StringComparison.Ordinal);
            }
            else
            {
                using HttpResponseMessage response = await send;
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
        }

        [Fact]
        public async Task Endpoint_WithOrigins_HasEndpointCorsPolicy()
        {
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(reports => reports
                        .AddEndpoint("cross", "/cross", e => e.WithOrigins("https://good.example").SetPreflightMaxAge(TimeSpan.FromMinutes(5)).AddHandler<NoopReportHandler>())
                        .AddEndpoint("same", "/same", e => e.AddHandler<NoopReportHandler>()));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(e => e.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);

            IReadOnlyList<Endpoint> endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints;
            Endpoint cross = Assert.Single(endpoints, x => ((RouteEndpoint)x).RoutePattern.RawText == "/cross");
            Endpoint same = Assert.Single(endpoints, x => ((RouteEndpoint)x).RoutePattern.RawText == "/same");

            Microsoft.AspNetCore.Cors.Infrastructure.CorsPolicy policy = Assert.IsAssignableFrom<Microsoft.AspNetCore.Cors.Infrastructure.ICorsPolicyMetadata>(
                cross.Metadata.GetMetadata<Microsoft.AspNetCore.Cors.Infrastructure.ICorsMetadata>()).Policy;
            Assert.Equal(["https://good.example"], policy.Origins);
            Assert.Equal(["POST"], policy.Methods);
            Assert.Equal(["Content-Type"], policy.Headers);
            Assert.Equal(TimeSpan.FromMinutes(5), policy.PreflightMaxAge);
            Assert.False(policy.SupportsCredentials);
            Assert.Null(same.Metadata.GetMetadata<Microsoft.AspNetCore.Cors.Infrastructure.ICorsMetadata>());
        }

        [Fact]
        public async Task Post_WithRequireCors_WritesSingleFrameworkCorsHeader()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://good.example"), c => c.RequireCors("p"), addCors: true);
            using HttpRequestMessage request = new(HttpMethod.Post, "/reports") { Content = Json(ValidBody) };
            request.Headers.Add("Origin", "https://good.example");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://good.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task Preflight_WithRequireCors_IsAnsweredByFramework()
        {
            using HttpClient client = await CreateClientAsync(e => e.WithOrigins("https://good.example"), c => c.RequireCors("p"), addCors: true);
            using HttpRequestMessage request = new(HttpMethod.Options, "/reports");
            request.Headers.Add("Origin", "https://good.example");
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "content-type");

            HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://good.example", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Contains("POST", string.Join(",", response.Headers.GetValues("Access-Control-Allow-Methods")));
        }

        [Fact]
        public async Task Endpoint_HasDefaultMetadata()
        {
            RecordingHandler.Received.Clear();
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(reports => reports.AddEndpoint("reports", "/reports", e => e.AddHandler<NoopReportHandler>()));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(e => e.MapReportReceivers());
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);

            EndpointDataSource dataSource = host.Services.GetRequiredService<EndpointDataSource>();

            Endpoint endpoint = Assert.Single(dataSource.Endpoints);

            Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>());
            Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Antiforgery.IAntiforgeryMetadata>());
            Assert.False(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Antiforgery.IAntiforgeryMetadata>()!.RequiresValidation);
            Assert.NotNull(endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IExcludeFromDescriptionMetadata>());
        }
    }
}
