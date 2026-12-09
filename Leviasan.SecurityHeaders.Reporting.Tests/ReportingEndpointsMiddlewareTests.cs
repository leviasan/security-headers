using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    internal sealed class NoopReportHandler : IReportHandler
    {
        public string Type => "x";
        public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    internal static class ReportingTestHost
    {
        public static async Task<HttpResponseMessage> GetAsync(Action<IServiceCollection> configureServices, Action<HttpContext>? beforeMiddleware = null)
        {
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(configureServices);
                _ = web.Configure(app =>
                {
                    _ = app.Use(async (context, next) =>
                    {
                        beforeMiddleware?.Invoke(context);
                        await next();
                    });
                    _ = app.UseReportingEndpoints();
                    app.Run(context => context.Response.WriteAsync("ok"));
                });
            }).Build();
            await host.StartAsync();
            using HttpClient client = host.GetTestClient();
            return await client.GetAsync("/");
        }

        public static string? Header(HttpResponseMessage response)
            => response.Headers.TryGetValues("Reporting-Endpoints", out IEnumerable<string>? values) ? string.Join(", ", values) : null;
    }

    public sealed class ReportingEndpointsMiddlewareTests
    {
        private static Task<HttpResponseMessage> GetAsync(Action<ReportingBuilder> configure, Action<HttpContext>? existing = null)
            => ReportingTestHost.GetAsync(services => services.AddReporting(configure), existing);

        [Fact]
        public async Task WhenNoEndpointsRegistered_DoesNotSetHeader()
        {
            HttpResponseMessage response = await ReportingTestHost.GetAsync(_ => { });

            Assert.Null(ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenEndpointRegistered_SetsHeader()
        {
            HttpResponseMessage response = await GetAsync(r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"));

            Assert.Equal("main-endpoint=\"https://example.com/csp-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenLocalAndExternalRegistered_SetsAllInHeader()
        {
            HttpResponseMessage response = await GetAsync(r => r
                .AddEndpoint("local", "/reports", e => e.AddHandler<NoopReportHandler>())
                .AddExternalEndpoint("vendor", "https://example.com/b"));

            string? header = ReportingTestHost.Header(response);
            Assert.Contains("local=\"/reports\"", header);
            Assert.Contains("vendor=\"https://example.com/b\"", header);
        }

        [Fact]
        public async Task WhenLocalEndpointRegistered_SetsHeader()
        {
            HttpResponseMessage response = await GetAsync(r => r.AddEndpoint("main-endpoint", "/csp-reports", e => e.AddHandler<NoopReportHandler>()));

            Assert.Equal("main-endpoint=\"/csp-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenExistingHeaderHasSameNameAndEquivalentUrl_MergesWithoutConflict()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"https://EXAMPLE.com/csp-reports\"");

            Assert.Equal("main-endpoint=\"https://EXAMPLE.com/csp-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenExistingHeaderHasSameNameButDifferentUrl_KeepsExisting()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"https://other.example.com/csp-reports\"");

            Assert.Equal("main-endpoint=\"https://other.example.com/csp-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenExistingHeaderHasDifferentName_MergesBoth()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("new-endpoint", "https://example.com/new"),
                context => context.Response.Headers["Reporting-Endpoints"] = "existing-endpoint=\"https://example.com/existing\"");

            string? header = ReportingTestHost.Header(response);
            Assert.Contains("existing-endpoint=\"https://example.com/existing\"", header);
            Assert.Contains("new-endpoint=\"https://example.com/new\"", header);
        }

        [Fact]
        public async Task WhenRelativeUrlAndEquivalentExisting_MergesWithoutConflict()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("main-endpoint", "/csp-reports"),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"/csp-reports\"");

            Assert.Equal("main-endpoint=\"/csp-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenRelativeUrlDiffersFromExisting_KeepsExisting()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("main-endpoint", "/csp-reports"),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"/other-reports\"");

            Assert.Equal("main-endpoint=\"/other-reports\"", ReportingTestHost.Header(response));
        }

        [Fact]
        public async Task WhenExistingIsAbsoluteAndConfiguredIsRelative_KeepsExisting()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("main-endpoint", "/csp-reports"),
                context => context.Response.Headers["Reporting-Endpoints"] = "main-endpoint=\"https://example.com/csp-reports\"");

            Assert.Equal("main-endpoint=\"https://example.com/csp-reports\"", ReportingTestHost.Header(response));
        }

        private static Task<HttpResponseMessage> GetLoggedAsync(ListLoggerProvider provider, Action<ReportingBuilder> configure, string existingHeader)
            => ReportingTestHost.GetAsync(
                services =>
                {
                    _ = services.AddReporting(configure);
                    _ = services.AddLogging(builder => builder.AddProvider(provider));
                },
                context => context.Response.Headers["Reporting-Endpoints"] = existingHeader);

        [Fact]
        public async Task WhenExistingHeaderIsMalformed_ReplacesItAndLogsWarning()
        {
            ListLoggerProvider provider = new();

            HttpResponseMessage response = await GetLoggedAsync(
                provider,
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                "main-endpoint=\"unterminated");

            Assert.Equal("main-endpoint=\"https://example.com/csp-reports\"", ReportingTestHost.Header(response));
            Assert.Contains(provider.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("not a valid structured dictionary"));
        }

        [Fact]
        public async Task WhenExistingEntryIsNotString_ReplacesItAndLogsWarning()
        {
            ListLoggerProvider provider = new();

            HttpResponseMessage response = await GetLoggedAsync(
                provider,
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                "main-endpoint=token");

            Assert.Equal("main-endpoint=\"https://example.com/csp-reports\"", ReportingTestHost.Header(response));
            Assert.Contains(provider.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("is not a string"));
        }

        [Fact]
        public async Task WhenExistingHeaderConflicts_KeepsExistingAndLogsError()
        {
            ListLoggerProvider provider = new();

            HttpResponseMessage response = await GetLoggedAsync(
                provider,
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                "main-endpoint=\"https://other.example.com/csp-reports\"");

            Assert.Equal("main-endpoint=\"https://other.example.com/csp-reports\"", ReportingTestHost.Header(response));

            Assert.Contains(provider.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("conflicts with"));
        }

        [Fact]
        public async Task WhenExistingHeaderIsValid_LogsNothing()
        {
            ListLoggerProvider provider = new();

            _ = await GetLoggedAsync(
                provider,
                r => r.AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"),
                "existing-endpoint=\"https://example.com/existing\"");

            Assert.DoesNotContain(provider.Entries, e => e.Level >= LogLevel.Warning);
        }

        [Fact]
        public async Task WhenExistingHeaderHasSeveralValues_CombinesThemAndMerges()
        {
            HttpResponseMessage response = await GetAsync(
                r => r.AddExternalEndpoint("c", "https://example.com/c"),
                context => context.Response.Headers["Reporting-Endpoints"] = new Microsoft.Extensions.Primitives.StringValues(["a=\"/a\"", "", "b=\"/b\""]));

            string? header = Assert.Single(response.Headers.GetValues("Reporting-Endpoints"));
            Assert.Contains("a=\"/a\"", header);
            Assert.Contains("b=\"/b\"", header);
            Assert.Contains("c=\"https://example.com/c\"", header);
        }

        [Fact]
        public async Task CallsNextMiddleware()
        {
            HttpResponseMessage response = await ReportingTestHost.GetAsync(_ => { });

            Assert.Equal("ok", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    internal sealed class ListLoggerProvider : ILoggerProvider
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new ListLogger(_entries);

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
}
