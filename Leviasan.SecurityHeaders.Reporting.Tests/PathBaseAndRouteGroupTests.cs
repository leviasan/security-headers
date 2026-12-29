using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Verifies that a local endpoint is advertised with the path at which it is served: behind a path base and inside a route group.
    /// Every test that expects a prefix also posts a report to the advertised path.
    /// </summary>
    public sealed class PathBaseAndRouteGroupTests
    {
        private const string Report = """[{"type":"x","body":{}}]""";

        private sealed class ListLoggerProvider(List<(LogLevel Level, string Message)> entries) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new ListLogger(entries);
            public void Dispose() { }

            private sealed class ListLogger(List<(LogLevel Level, string Message)> entries) : ILogger
            {
                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
                public bool IsEnabled(LogLevel logLevel) => true;
                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                {
                    lock (entries)
                    {
                        entries.Add((logLevel, formatter(state, exception)));
                    }
                }
            }
        }

        /// <summary>
        /// Records the value of the route parameter <c>tenant</c> of every delivery it receives.
        /// </summary>
        private sealed class TenantRecordingHandler : IReportHandler
        {
            private readonly List<string?> _tenants = [];

            public string Type => "x";

            public IReadOnlyList<string?> Tenants
            {
                get
                {
                    lock (_tenants)
                    {
                        return [.. _tenants];
                    }
                }
            }

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                lock (_tenants)
                {
                    _tenants.Add(context.Request.RouteValues["tenant"] as string);
                }
                return ValueTask.CompletedTask;
            }
        }

        /// <summary>
        /// Maps the report receivers and <c>GET /dashboard</c> in a route group with the specified prefix.
        /// </summary>
        private static void MapGroupWithDashboard(IEndpointRouteBuilder endpoints, string prefix)
        {
            RouteGroupBuilder group = endpoints.MapGroup(prefix);
            _ = group.MapReportReceivers();
            _ = group.MapGet("/dashboard", static context => context.Response.WriteAsync("ok"));
        }

        /// <summary>
        /// Starts a test server with the pipeline: <paramref name="beforeHeader"/>, <c>UseReportingEndpoints</c>, <paramref name="afterHeader"/>, routing,
        /// and the endpoints: <c>GET /page</c> and whatever <paramref name="map"/> adds.
        /// </summary>
        private static async Task<IHost> StartAsync(
            Action<ReportingBuilder> configure,
            Action<IEndpointRouteBuilder> map,
            Action<IApplicationBuilder>? beforeHeader = null,
            Action<IApplicationBuilder>? afterHeader = null,
            List<(LogLevel Level, string Message)>? logs = null)
        {
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddReporting(configure);
                    _ = services.AddLogging(b => b.AddProvider(new ListLoggerProvider(logs ?? [])));
                });
                _ = web.Configure(app =>
                {
                    beforeHeader?.Invoke(app);
                    _ = app.UseReportingEndpoints();
                    afterHeader?.Invoke(app);
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(endpoints =>
                    {
                        _ = endpoints.MapGet("/page", static context => context.Response.WriteAsync("ok"));
                        map.Invoke(endpoints);
                    });
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);
            return host;
        }

        private static async Task<string?> HeaderAsync(IHost host, string path)
        {
            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return ReportingTestHost.Header(response);
        }

        private static async Task<HttpStatusCode> PostAsync(IHost host, string path)
            => (await ReceiverTestHost.SendAsync(host, HttpMethod.Post, path, ReceiverTestHost.Reports(Report))).StatusCode;

        [Fact]
        public async Task PathBase_IsPrependedToLocalEndpoint_AndAdvertisedPathReceivesReports()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/app"));

            Assert.Equal("main=\"/app/reports/main\"", await HeaderAsync(host, "/app/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/app/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task PathBase_WhenRequestIsOutsideOfIt_AdvertisesDeclaredPath()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/app"));

            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task PathBase_IsNotPrependedToExternalEndpoints()
        {
            using IHost host = await StartAsync(
                r => r
                    .AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler()))
                    .AddExternalEndpoint("relative", "/r")
                    .AddExternalEndpoint("vendor", "https://reports.example/r"),
                e => e.MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/app"));

            Assert.Equal(
                "main=\"/app/reports/main\", relative=\"/r\", vendor=\"https://reports.example/r\"",
                await HeaderAsync(host, "/app/page"));
        }

        [Fact]
        public async Task PathBase_IsAdvertisedInEscapedForm()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/my app"));

            Assert.Equal("main=\"/my%20app/reports/main\"", await HeaderAsync(host, "/my%20app/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/my%20app/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task PathBase_WithTrailingSlash_IsAdvertisedWithoutDoubleSlash()
        {
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                e => e.MapReportReceivers(),
                beforeHeader: app => app.Use(async (context, next) =>
                {
                    context.Request.PathBase = new PathString("/app/");
                    await next(context);
                }));

            Assert.Equal("main=\"/app/reports/main\"", await HeaderAsync(host, "/page"));
        }

        [Fact]
        public async Task PathBase_SetAfterUseReportingEndpoints_IsNotAdvertised()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapReportReceivers(),
                afterHeader: app => app.UsePathBase("/app"));

            // The path base is read when the request enters UseReportingEndpoints, so the result does not depend on when the response starts
            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/app/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task RouteGroup_PrefixIsPrependedToLocalEndpoint_AndAdvertisedPathReceivesReports()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapGroup("/api").MapReportReceivers());

            Assert.Equal("main=\"/api/reports/main\"", await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/api/reports/main"));
            Assert.Equal(HttpStatusCode.NotFound, await PostAsync(host, "/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task RouteGroup_WithSeveralLocalEndpoints_PrependsPrefixToEachAndKeepsExternalUnchanged()
        {
            RecordingReportHandler first = new();
            RecordingReportHandler second = new();
            using IHost host = await StartAsync(
                r => r
                    .AddEndpoint("first", "/reports/first", e => e.AddHandler(first))
                    .AddExternalEndpoint("vendor", "https://reports.example/r")
                    .AddEndpoint("second", "/reports/second", e => e.AddHandler(second)),
                e => e.MapGroup("/api").MapReportReceivers());

            Assert.Equal(
                "first=\"/api/reports/first\", vendor=\"https://reports.example/r\", second=\"/api/reports/second\"",
                await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/api/reports/second"));
            Assert.Empty(first.Received);
            _ = Assert.Single(second.Received);
        }

        [Fact]
        public async Task NestedRouteGroups_BehindPathBase_AdvertiseFullPath()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapGroup("/api").MapGroup("/v1").MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/app"));

            Assert.Equal("main=\"/app/api/v1/reports/main\"", await HeaderAsync(host, "/app/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/app/api/v1/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Theory]
        [InlineData("/my api", "/my%20api")]
        [InlineData("/caf\u00e9", "/caf%C3%A9")]
        [InlineData("/a|b", "/a%7Cb")]
        public async Task RouteGroup_PrefixIsAdvertisedInEscapedForm(string prefix, string escaped)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapGroup(prefix).MapReportReceivers());

            Assert.Equal($"main=\"{escaped}/reports/main\"", await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, escaped + "/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task RouteGroup_WhenEndpointPathHasTrailingSlash_KeepsIt()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/", e => e.AddHandler(handler)),
                e => e.MapGroup("/api").MapReportReceivers());

            Assert.Equal("main=\"/api/reports/\"", await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/api/reports/"));
            _ = Assert.Single(handler.Received);
        }

        [Theory]
        [InlineData("")]
        [InlineData("/")]
        public async Task RouteGroup_WithEmptyPrefix_AdvertisesDeclaredPath(string prefix)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => e.MapGroup(prefix).MapReportReceivers());

            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/page"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/reports/main"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task RouteParameter_TakesValueFromCurrentRequest_AndAdvertisedPathReceivesReports()
        {
            TenantRecordingHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => MapGroupWithDashboard(e, "/{tenant}"));

            Assert.Equal("main=\"/acme/reports/main\"", await HeaderAsync(host, "/acme/dashboard"));
            Assert.Equal("main=\"/globex/reports/main\"", await HeaderAsync(host, "/globex/dashboard"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/acme/reports/main"));
            Assert.Equal(new[] { "acme" }, handler.Tenants);
        }

        [Fact]
        public async Task RouteParameter_WhenRequestHasNoValue_EndpointIsLeftOutOfHeaderWithoutLogging()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(
                r => r
                    .AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler()))
                    .AddExternalEndpoint("vendor", "https://reports.example/r"),
                e => MapGroupWithDashboard(e, "/{tenant}"),
                logs: logs);

            Assert.Equal("vendor=\"https://reports.example/r\"", await HeaderAsync(host, "/page"));
            Assert.Equal("main=\"/acme/reports/main\", vendor=\"https://reports.example/r\"", await HeaderAsync(host, "/acme/dashboard"));
            lock (logs)
            {
                Assert.DoesNotContain(logs, static l => l.Level >= LogLevel.Warning);
            }
        }

        [Fact]
        public async Task RouteParameter_WhenRequestHasNoValueAndNoOtherEndpoint_HeaderIsNotWritten()
        {
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                e => MapGroupWithDashboard(e, "/{tenant}"));

            Assert.Null(await HeaderAsync(host, "/page"));
        }

        [Theory]
        [InlineData("/my%20co", "my co")]
        [InlineData("/caf%C3%A9", "caf\u00e9")]
        [InlineData("/acme-1", "acme-1")]
        public async Task RouteParameter_ValueIsAdvertisedAsEscapedSegment_AndReceiverGetsTheSameValue(string escaped, string tenant)
        {
            TenantRecordingHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => MapGroupWithDashboard(e, "/{tenant}"));

            Assert.Equal($"main=\"{escaped}/reports/main\"", await HeaderAsync(host, escaped + "/dashboard"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, escaped + "/reports/main"));
            Assert.Equal(new[] { tenant }, handler.Tenants);
        }

        [Fact]
        public async Task RouteParameters_BehindPathBaseAndLiteralSegments_AdvertiseFullPath()
        {
            TenantRecordingHandler handler = new();
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(handler)),
                e => MapGroupWithDashboard(e.MapGroup("/api/{region}"), "/v1/{tenant}"),
                beforeHeader: app => app.UsePathBase("/app"));

            Assert.Equal("main=\"/app/api/eu/v1/acme/reports/main\"", await HeaderAsync(host, "/app/api/eu/v1/acme/dashboard"));
            Assert.Equal(HttpStatusCode.NoContent, await PostAsync(host, "/app/api/eu/v1/acme/reports/main"));
            Assert.Equal(new[] { "acme" }, handler.Tenants);
        }

        [Fact]
        public async Task RouteParameter_WithConstraint_IsSupported()
        {
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                e => MapGroupWithDashboard(e, "/{tenant:alpha}"));

            Assert.Equal("main=\"/acme/reports/main\"", await HeaderAsync(host, "/acme/dashboard"));
        }

        [Theory]
        [InlineData("/{**tenant}")]
        [InlineData("/{tenant?}")]
        [InlineData("/{tenant=acme}")]
        [InlineData("/t-{tenant}")]
        [InlineData("/api/{region}.{tenant}/v1")]
        public async Task RouteGroup_WhenPrefixSegmentIsNotLiteralOrRequiredParameter_AdvertisesDeclaredPathAndLogsErrorOnce(string prefix)
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                e => e.MapGroup(prefix).MapReportReceivers(),
                logs: logs);

            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/page"));
            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/page"));

            List<(LogLevel Level, string Message)> errors;
            lock (logs)
            {
                errors = [.. logs.Where(static l => l.Level == LogLevel.Error)];
            }
            (LogLevel _, string message) = Assert.Single(errors);
            Assert.Contains("'main'", message, StringComparison.Ordinal);
            Assert.Contains("cannot be advertised", message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task WhenReceiversAreNotMapped_AdvertisesDeclaredPathWithoutError()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                static _ => { },
                logs: logs);

            Assert.Equal("main=\"/reports/main\"", await HeaderAsync(host, "/page"));
            lock (logs)
            {
                Assert.DoesNotContain(logs, static l => l.Level == LogLevel.Error);
            }
        }

        [Fact]
        public async Task WhenExistingHeaderDeclaresTheServedPath_IsKeptWithoutConflict()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(
                r => r.AddEndpoint("main", "/reports/main", e => e.AddHandler(new NoopReportHandler())),
                e => e.MapGroup("/api").MapReportReceivers(),
                beforeHeader: app => app.UsePathBase("/app").Use(async (context, next) =>
                {
                    context.Response.Headers["Reporting-Endpoints"] = "main=\"/app/api/reports/main\"";
                    await next(context);
                }),
                logs: logs);

            Assert.Equal("main=\"/app/api/reports/main\"", await HeaderAsync(host, "/app/page"));
            lock (logs)
            {
                Assert.DoesNotContain(logs, static l => l.Level == LogLevel.Error);
            }
        }
    }
}