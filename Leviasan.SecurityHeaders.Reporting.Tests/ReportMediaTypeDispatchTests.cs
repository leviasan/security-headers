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
    public sealed class ReportMediaTypeDispatchTests
    {
        private const string MediaType = "application/vnd.test+json";

        private sealed class TestHandler(string type, List<(string Handler, ReportEnvelope Report)> received, Exception? failure = null, string name = "") : IReportHandler
        {
            public string MediaType => ReportMediaTypeDispatchTests.MediaType;
            public string Type => type;
            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                lock (received)
                {
                    received.Add((name, report));
                }

                return failure is null ? ValueTask.CompletedTask : throw failure;
            }
        }

        private sealed class DefaultMediaTypeHandler(List<(string Handler, ReportEnvelope Report)> received) : IReportHandler
        {
            public string Type => "custom";
            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                lock (received)
                {
                    received.Add(("default", report));
                }

                return ValueTask.CompletedTask;
            }
        }

        private sealed class AbortingHandler : IReportHandler
        {
            public string MediaType => ReportMediaTypeDispatchTests.MediaType;
            public string Type => "a";
            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                context.Abort();
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.CompletedTask;
            }
        }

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

        private static async Task<HttpClient> CreateClientAsync(List<(LogLevel Level, string Message)> logs, params IReportHandler[] handlers)
        {
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddLogging(b => b.AddProvider(new ListLoggerProvider(logs)));
                    _ = services.AddReporting(reports => reports.AddEndpoint("reports", "/reports", e =>
                    {
                        foreach (IReportHandler handler in handlers)
                        {
                            _ = e.AddHandler(handler);
                        }
                    }));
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

        private static StringContent Json(string body)
            => new(body, Encoding.UTF8, new MediaTypeHeaderValue(MediaType));

        [Fact]
        public async Task Post_WhenPayloadHasMetadata_ProjectsItIntoEnvelope()
        {
            List<(string, ReportEnvelope)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("custom", received));

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""{"age":5,"url":"https://example.com/","user_agent":"UA","x":1}"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(received).Item2;
            Assert.Equal("custom", report.Type);
            Assert.Equal(5, report.Age);
            Assert.Equal("https://example.com/", report.Url);
            Assert.Equal("UA", report.UserAgent);
            Assert.Equal(1, report.Body.GetProperty("x").GetInt32());
            Assert.Equal(5, report.Body.GetProperty("age").GetInt32());
        }

        [Theory]
        [InlineData("""{"age":"5","url":1,"user_agent":null}""")]
        [InlineData("""{"age":true}""")]
        [InlineData("""{}""")]
        public async Task Post_WhenMetadataMissingOrInvalid_UsesDefaults(string payload)
        {
            List<(string, ReportEnvelope)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("custom", received));

            HttpResponseMessage response = await client.PostAsync("/reports", Json(payload), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(received).Item2;
            Assert.Equal(0, report.Age);
            Assert.Null(report.Url);
            Assert.Null(report.UserAgent);
        }

        [Fact]
        public async Task Post_WhenAgeIsNegative_PassesItThrough()
        {
            List<(string, ReportEnvelope)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("custom", received));

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""{"age":-1}"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(-1, Assert.Single(received).Item2.Age);
        }

        [Fact]
        public async Task Post_WhenStandardReportHasNegativeAge_PassesItThrough()
        {
            List<(string, ReportEnvelope)> received = [];
            using HttpClient client = await CreateClientAsync([], new DefaultMediaTypeHandler(received));
            using StringContent content = new("""[{"type":"custom","age":-1,"body":{}}]""", Encoding.UTF8, new MediaTypeHeaderValue("application/reports+json"));

            HttpResponseMessage response = await client.PostAsync("/reports", content, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(-1, Assert.Single(received).Item2.Age);
        }

        [Theory]
        [InlineData("""[{"n":1}]""")]
        [InlineData("""[]""")]
        [InlineData("""1""")]
        [InlineData("""null""")]
        [InlineData("not json")]
        public async Task Post_WhenBodyIsNotJsonObject_Returns400(string payload)
        {
            List<(string, ReportEnvelope)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("custom", received));

            HttpResponseMessage response = await client.PostAsync("/reports", Json(payload), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(received);
        }

        [Fact]
        public async Task Post_WhenHandlersUseDifferentMediaTypes_EachGetsOnlyItsOwnRequests()
        {
            List<(string Handler, ReportEnvelope Report)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("custom", received, name: "vendor"), new DefaultMediaTypeHandler(received));
            using StringContent standard = new("""[{"type":"custom","body":{}}]""", Encoding.UTF8, new MediaTypeHeaderValue("application/reports+json"));

            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/reports", standard, TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal("default", Assert.Single(received).Handler);

            received.Clear();
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/reports", Json("""{"n":1}"""), TestContext.Current.CancellationToken)).StatusCode);
            Assert.Equal("vendor", Assert.Single(received).Handler);
        }

        [Fact]
        public async Task Post_WhenSameMediaTypeHasDifferentTypes_DispatchesObjectToEveryType()
        {
            List<(string Handler, ReportEnvelope Report)> received = [];
            using HttpClient client = await CreateClientAsync([], new TestHandler("a", received, name: "A"), new TestHandler("b", received, name: "B"));

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""{"n":1}"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(2, received.Count);
            _ = Assert.Single(received, r => r.Handler == "A" && r.Report.Type == "a");
            _ = Assert.Single(received, r => r.Handler == "B" && r.Report.Type == "b");
        }

        [Fact]
        public async Task Post_WhenHandlerThrows_LogsHandlerTypeAndStillRunsOthers()
        {
            List<(string Handler, ReportEnvelope Report)> received = [];
            List<(LogLevel Level, string Message)> logs = [];
            using HttpClient client = await CreateClientAsync(
                logs,
                new TestHandler("a", received, new InvalidOperationException("boom"), "A"),
                new TestHandler("b", received, name: "B"));

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""{"n":1}"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(2, received.Count);
            (LogLevel level, string message) = Assert.Single(logs, l => l.Level == LogLevel.Error);
            Assert.Equal(LogLevel.Error, level);
            Assert.Contains(nameof(TestHandler), message);
            Assert.Contains("'a'", message);
        }

        [Fact]
        public async Task Post_WhenHandlerThrowsOperationCanceledWithoutAbort_LogsAndReturns204()
        {
            List<(string, ReportEnvelope)> received = [];
            List<(LogLevel Level, string Message)> logs = [];
            using HttpClient client = await CreateClientAsync(logs, new TestHandler("a", received, new OperationCanceledException()));

            HttpResponseMessage response = await client.PostAsync("/reports", Json("""{"n":1}"""), TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(logs, l => l.Level == LogLevel.Error);
        }

        [Fact]
        public async Task Post_WhenRequestIsAborted_PropagatesCancellationWithoutLogging()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using HttpClient client = await CreateClientAsync(logs, new AbortingHandler());

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.PostAsync("/reports", Json("""{"n":1}"""), TestContext.Current.CancellationToken));

            Assert.DoesNotContain(logs, l => l.Level == LogLevel.Error);
        }
    }
}
