using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Verifies that the receiver leaves out a part of a delivery instead of rejecting the whole of it, what it still rejects,
    /// the warnings it logs in both cases, and the default body size limit.
    /// </summary>
    public sealed class ReportReceiverToleranceTests
    {
        private const string Vendor = "application/vnd.example-report+json";
        private const int DefaultMaxBodySize = 512 * 1024;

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

        private sealed class UnknownLengthContent : HttpContent
        {
            private readonly byte[] _bytes;

            public UnknownLengthContent(string body)
            {
                _bytes = Encoding.UTF8.GetBytes(body);
                Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.ReportsJson);
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(_bytes, 0, _bytes.Length);

            protected override bool TryComputeLength(out long length)
            {
                length = -1;
                return false;
            }
        }

        private static Task<IHost> StartAsync(List<(LogLevel Level, string Message)> logs, IReportHandler handler, Action<ReportEndpointBuilder>? configure = null)
            => ReceiverTestHost.StartAsync(
                r => r.AddEndpoint("main", "/r", e =>
                {
                    _ = e.AddHandler(handler);
                    configure?.Invoke(e);
                }),
                services: s => s.AddLogging(b => b.AddProvider(new ListLoggerProvider(logs))));

        private static Task<HttpResponseMessage> PostAsync(IHost host, string json, string mediaType = MediaTypeNames.ReportsJson)
            => ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json, mediaType));

        /// <summary>
        /// Returns the warnings that the receiver logged for the endpoint <c>main</c>.
        /// </summary>
        private static List<string> Warnings(List<(LogLevel Level, string Message)> logs)
        {
            lock (logs)
            {
                return [.. logs.Where(static l => l.Level == LogLevel.Warning && l.Message.StartsWith("Reporting endpoint 'main'", StringComparison.Ordinal)).Select(static l => l.Message)];
            }
        }

        /// <summary>
        /// Returns the report types that the receiver announced at the information level as having no handler on the endpoint <c>main</c>.
        /// </summary>
        private static List<string> AnnouncedTypes(List<(LogLevel Level, string Message)> logs)
        {
            const string prefix = "Reporting endpoint 'main' has no handler for the report type ";
            lock (logs)
            {
                return [.. logs
                    .Where(static l => l.Level == LogLevel.Information && l.Message.StartsWith(prefix, StringComparison.Ordinal))
                    .Select(static l => l.Message[prefix.Length..])];
            }
        }

        private static string ReportsOfTypes(IEnumerable<string> types)
            => "[" + string.Join(',', types.Select(static t => "{\"type\":\"" + t + "\",\"body\":{}}")) + "]";

        private static int[] Numbers(RecordingReportHandler handler) => [.. handler.Received.Select(static x => x.Body.GetProperty("n").GetInt32())];

        [Fact]
        public async Task ValidDelivery_LogsNoWarning()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxReports(2));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"x","body":{"n":1}},{"type":"other","body":{}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1 }, Numbers(handler));
            Assert.Empty(Warnings(logs));
        }

        [Fact]
        public async Task MalformedReports_AreSkipped_OthersAreDispatchedInOrder_AndOneWarningIsLogged()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler);

            HttpResponseMessage response = await PostAsync(host, """[{"type":"x","body":{"n":1}},1,{"type":"x"},{"type":"x","body":{"n":2}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1, 2 }, Numbers(handler));
            string warning = Assert.Single(Warnings(logs));
            Assert.Contains("2 malformed reports were skipped", warning, StringComparison.Ordinal);
            Assert.Contains("0 reports over the limit of 100 per request were dropped", warning, StringComparison.Ordinal);
        }

        [Fact]
        public async Task OnlyMalformedReports_Returns204_AndLogsWarning()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler);

            HttpResponseMessage response = await PostAsync(host, """[null,{"type":"","body":{}},{"type":"x","body":[]}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(handler.Received);
            Assert.Contains("3 malformed reports were skipped", Assert.Single(Warnings(logs)), StringComparison.Ordinal);
        }

        [Fact]
        public async Task ReportsOverLimit_AreDropped_FirstOnesAreDispatched_AndOneWarningIsLogged()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxReports(2));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"x","body":{"n":1}},{"type":"x","body":{"n":2}},{"type":"x","body":{"n":3}},{"type":"x","body":{"n":4}},{"type":"x","body":{"n":5}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1, 2 }, Numbers(handler));
            string warning = Assert.Single(Warnings(logs));
            Assert.Contains("0 malformed reports were skipped", warning, StringComparison.Ordinal);
            Assert.Contains("3 reports over the limit of 2 per request were dropped", warning, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ReportsOfTypeWithoutHandler_DoNotCountTowardLimit_AndAreNotLogged()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxReports(2));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"other","body":{}},{"type":"x","body":{"n":1}},{"type":"other","body":null},{"type":"other","body":{}},{"type":"x","body":{"n":2}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1, 2 }, Numbers(handler));
            Assert.Empty(Warnings(logs));
        }

        [Fact]
        public async Task ReportsOfTypeWithoutHandler_AreNotCountedAsDropped()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxReports(1));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"other","body":{}},{"type":"x","body":{"n":1}},{"type":"other","body":{}},{"type":"x","body":{"n":2}},{"type":"other","body":{}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1 }, Numbers(handler));
            string warning = Assert.Single(Warnings(logs));
            Assert.Contains("0 malformed reports were skipped", warning, StringComparison.Ordinal);
            Assert.Contains("1 reports over the limit of 1 per request were dropped", warning, StringComparison.Ordinal);
        }

        [Fact]
        public async Task SeveralHandlersOfDifferentTypes_ShareTheLimitInArrayOrder()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler first = new("x");
            RecordingReportHandler second = new("y");
            using IHost host = await StartAsync(logs, first, e => e.AddHandler(second).WithMaxReports(2));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"y","body":{"n":1}},{"type":"x","body":{"n":2}},{"type":"y","body":{"n":3}}]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 2 }, Numbers(first));
            Assert.Equal(new[] { 1 }, Numbers(second));
            Assert.Contains("1 reports over the limit of 2 per request were dropped", Assert.Single(Warnings(logs)), StringComparison.Ordinal);
        }

        [Fact]
        public async Task TypeWithoutHandler_IsAnnouncedAtInformationLevel_OncePerType()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new("csp_violation");
            using IHost host = await StartAsync(logs, handler);

            _ = await PostAsync(host, """[{"type":"csp-violation","body":{}},{"type":"deprecation","body":{}},{"type":"csp-violation","body":{}}]""");
            _ = await PostAsync(host, """[{"type":"deprecation","body":{}},{"type":"csp-violation","body":{}},{"type":"crash","body":{}}]""");

            Assert.Empty(handler.Received);
            Assert.Equal(new[] { "csp-violation", "deprecation", "crash" }, AnnouncedTypes(logs));
            Assert.Empty(Warnings(logs));
        }

        [Fact]
        public async Task TypeWithHandler_IsNotAnnounced()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler);

            _ = await PostAsync(host, """[{"type":"x","body":{"n":1}},{"type":"x"},5]""");

            Assert.Equal(new[] { 1 }, Numbers(handler));
            Assert.Empty(AnnouncedTypes(logs));
        }

        [Fact]
        public async Task TypesWithoutHandler_AreAnnouncedForAtMostTwentyTypes()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(logs, new RecordingReportHandler());
            string[] types = [.. Enumerable.Range(1, 25).Select(static i => "t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];

            _ = await PostAsync(host, ReportsOfTypes(types));
            _ = await PostAsync(host, ReportsOfTypes(["t26", "t1", "t25"]));

            Assert.Equal(types[..20], AnnouncedTypes(logs));
        }

        [Theory]
        [InlineData("a b")]
        [InlineData("a\\nb")]
        [InlineData("caf\\u00e9")]
        [InlineData("\\u0007")]
        [InlineData("9lives")]
        [InlineData("~!")]
        [InlineData("a(b)")]
        [InlineData("a,b")]
        public async Task TypeThatIsNotAToken_IsNotAnnounced(string jsonType)
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(logs, new RecordingReportHandler());

            HttpResponseMessage response = await PostAsync(host, ReportsOfTypes([jsonType]));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(AnnouncedTypes(logs));
        }

        [Theory]
        [InlineData("csp-violation")]
        [InlineData("permissions-policy-violation")]
        [InlineData("*a:b/c.d_e~1")]
        [InlineData("CamelCase")]
        [InlineData("a'b`c")]
        public async Task TypeThatIsAToken_IsAnnounced(string type)
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(logs, new RecordingReportHandler());

            _ = await PostAsync(host, ReportsOfTypes([type]));

            Assert.Equal(new[] { type }, AnnouncedTypes(logs));
        }

        [Fact]
        public async Task TypeLongerThan64Characters_IsNotAnnounced()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(logs, new RecordingReportHandler());
            string atLimit = new('y', 64);
            string overLimit = new('z', 65);

            _ = await PostAsync(host, ReportsOfTypes([overLimit, atLimit]));

            Assert.Equal(new[] { atLimit }, AnnouncedTypes(logs));
        }

        [Fact]
        public async Task MalformedReports_DoNotCountTowardLimit_AndBothCountersAreLogged()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxReports(2));

            HttpResponseMessage response = await PostAsync(host, """[1,{"type":"x","body":{"n":1}},{"type":"x"},{"type":"x","body":{"n":2}},{"type":"x","body":{"n":3}},7]""");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new[] { 1, 2 }, Numbers(handler));
            string warning = Assert.Single(Warnings(logs));
            Assert.Contains("3 malformed reports were skipped", warning, StringComparison.Ordinal);
            Assert.Contains("1 reports over the limit of 2 per request were dropped", warning, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Warning_DoesNotContainReportContent()
        {
            List<(LogLevel Level, string Message)> logs = [];
            using IHost host = await StartAsync(logs, new RecordingReportHandler(), e => e.WithMaxReports(1));

            _ = await PostAsync(host, """[{"type":"x","body":{}},{"type":"secret-marker","url":"https://example.com/secret-marker","body":"secret-marker"},"secret-marker"]""");
            _ = await PostAsync(host, """{"secret-marker":1}""");
            _ = await PostAsync(host, """[{"type":"secret-marker" """);

            List<string> warnings = Warnings(logs);
            Assert.Equal(3, warnings.Count);
            Assert.DoesNotContain(warnings, static w => w.Contains("secret-marker", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("not json", "the body is not valid JSON")]
        [InlineData("", "the body is not valid JSON")]
        [InlineData("""{"type":"x","body":{}}""", "the body is not a JSON array of reports")]
        [InlineData("5", "the body is not a JSON array of reports")]
        public async Task BodyThatCannotBeRead_Returns400_AndLogsWarning(string json, string reason)
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler);

            HttpResponseMessage response = await PostAsync(host, json);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(handler.Received);
            Assert.Equal($"Reporting endpoint 'main' rejected a delivery with 400: {reason}", Assert.Single(Warnings(logs)));
        }

        [Theory]
        [InlineData("not json", "the body is not valid JSON")]
        [InlineData("[]", "the body is not a JSON object")]
        public async Task HandlerDefinedMediaType_BodyThatCannotBeRead_Returns400_AndLogsWarning(string json, string reason)
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new("vendor", Vendor);
            using IHost host = await StartAsync(logs, handler);

            HttpResponseMessage response = await PostAsync(host, json, Vendor);

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(handler.Received);
            Assert.Equal($"Reporting endpoint 'main' rejected a delivery with 400: {reason}", Assert.Single(Warnings(logs)));
        }

        [Fact]
        public async Task BodyLargerThanLimit_Returns413_AndLogsWarning()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxBodySize(20));

            HttpResponseMessage response = await PostAsync(host, """[{"type":"x","body":{"n":1}}]""");

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Empty(handler.Received);
            Assert.Equal("Reporting endpoint 'main' rejected a delivery with 413: the body is larger than the limit of 20 bytes", Assert.Single(Warnings(logs)));
        }

        [Fact]
        public async Task BodyLargerThanLimit_WithoutContentLength_Returns413_AndLogsWarning()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler, e => e.WithMaxBodySize(20));
            UnknownLengthContent content = new("""[{"type":"x","body":{"n":1}}]""");

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", content);

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Empty(handler.Received);
            Assert.Equal("Reporting endpoint 'main' rejected a delivery with 413: the body is larger than the limit of 20 bytes", Assert.Single(Warnings(logs)));
        }

        [Fact]
        public async Task DefaultBodySizeLimit_Is512Kilobytes()
        {
            List<(LogLevel Level, string Message)> logs = [];
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(logs, handler);
            const string prefix = """[{"type":"x","body":{"n":1,"p":" """;
            const string suffix = """ "}}]""";
            string atLimit = prefix + new string('a', DefaultMaxBodySize - prefix.Length - suffix.Length) + suffix;
            string overLimit = prefix + new string('a', DefaultMaxBodySize - prefix.Length - suffix.Length + 1) + suffix;

            HttpResponseMessage accepted = await PostAsync(host, atLimit);
            HttpResponseMessage rejected = await PostAsync(host, overLimit);

            Assert.Equal(DefaultMaxBodySize, Encoding.UTF8.GetByteCount(atLimit));
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
            Assert.Equal(new[] { 1 }, Numbers(handler));
            Assert.Equal("Reporting endpoint 'main' rejected a delivery with 413: the body is larger than the limit of 524288 bytes", Assert.Single(Warnings(logs)));
        }
    }
}