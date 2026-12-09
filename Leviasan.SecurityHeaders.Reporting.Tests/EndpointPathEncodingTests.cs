using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class EndpointPathEncodingTests
    {
        private const string Body = """[{"type":"x","age":0,"url":"https://app.example/","user_agent":"ua","body":{}}]""";
        private const string Cyrillic = "/отчёты";
        private const string CyrillicEscaped = "/%D0%BE%D1%82%D1%87%D1%91%D1%82%D1%8B";

        public static TheoryData<string, string> Paths => new()
        {
            { Cyrillic, Cyrillic },
            { Cyrillic, CyrillicEscaped },
            { "/my reports", "/my%20reports" },
            { "/my%20reports", "/my%20reports" },
            { "/reports/звіт", "/reports/звіт" },
        };

        [Theory]
        [MemberData(nameof(Paths))]
        public async Task LocalEndpoint_WithEscapedCharacters_ReceivesReports(string declared, string requested)
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", declared, e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, requested, ReceiverTestHost.Reports(Body));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("x", Assert.Single(handler.Received).Type);
        }

        [Fact]
        public async Task LocalEndpoint_WithEscapedCharacters_RejectsOptionsWith405()
        {
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", Cyrillic, e => e.AddHandler(new NoopReportHandler())));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Options, Cyrillic);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
        }

        [Fact]
        public async Task LocalEndpoint_WithEscapedCharacters_IgnoresCase()
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", Cyrillic, e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/ОТЧЁТЫ", ReceiverTestHost.Reports(Body));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task LocalEndpoint_WithEscapedCharacters_DoesNotServeOtherPaths()
        {
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", Cyrillic, e => e.AddHandler(new NoopReportHandler())));

            using HttpResponseMessage escapedLiteral = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/%25D0%25BE", ReceiverTestHost.Reports(Body));
            using HttpResponseMessage subPath = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, Cyrillic + "/x", ReceiverTestHost.Reports(Body));

            Assert.Equal(HttpStatusCode.NotFound, escapedLiteral.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, subPath.StatusCode);
        }

        [Theory]
        [InlineData(Cyrillic, CyrillicEscaped)]
        [InlineData("/my reports", "/my%20reports")]
        [InlineData("/my%20reports", "/my%20reports")]
        public async Task LocalEndpoint_IsAdvertisedInEscapedForm(string declared, string advertised)
        {
            using HttpResponseMessage response = await ReportingTestHost.GetAsync(s => s.AddReporting(r => r.AddEndpoint("main", declared, e => e.AddHandler(new NoopReportHandler()))));

            Assert.Equal($"main=\"{advertised}\"", ReportingTestHost.Header(response));
        }

        [Theory]
        [InlineData(Cyrillic, Cyrillic)]
        [InlineData(Cyrillic, CyrillicEscaped)]
        [InlineData(Cyrillic, "/ОТЧЁТЫ")]
        [InlineData("/my reports", "/my%20reports")]
        [InlineData("/my%20reports", "/my reports")]
        public void AddEndpoint_AtSameEscapedPath_ThrowsInvalidOperationException(string first, string second)
        {
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddEndpoint("a", first, e => e.AddHandler(new NoopReportHandler()))
                .AddEndpoint("b", second, e => e.AddHandler(new NoopReportHandler()))));

            Assert.Contains("local endpoint", exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void AddEndpoint_WhenPathIsNull_ThrowsArgumentException()
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", null!, e => e.AddHandler(new NoopReportHandler()))));

            Assert.Equal("path", exception.ParamName);
        }

        [Fact]
        public void AddEndpoint_WhenPathDoesNotStartWithSlash_ThrowsArgumentException()
            => Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "reports", e => e.AddHandler(new NoopReportHandler()))));
    }
}
