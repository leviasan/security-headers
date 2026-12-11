using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Local endpoint paths must be routed literally and must not be resolved by the browser to another path.
    /// </summary>
    public sealed class EndpointPathValidationTests
    {
        private const string Body = """[{"type":"x","age":0,"url":"https://app.example/","user_agent":"ua","body":{}}]""";

        [Theory]
        [InlineData("/reports?x=1")]
        [InlineData("/reports%3Fx=1")]
        [InlineData("/{id}")]
        [InlineData("/%7Bid%7D")]
        [InlineData("/reports}")]
        [InlineData("/reports#f")]
        [InlineData("/reports%23f")]
        public void AddEndpoint_WhenPathIsNotLiteralRoute_ThrowsArgumentException(string path)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("main", path, e => e.AddHandler(new NoopReportHandler()))));

            Assert.Equal("path", exception.ParamName);
            Assert.Contains("must not contain '?', '#', '{' or '}'", exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("/a/../r")]
        [InlineData("/a/./r")]
        [InlineData("/..")]
        [InlineData("/r/.")]
        [InlineData("/a/%2E%2E/r")]
        [InlineData("/a/.%2e/r")]
        [InlineData("//reports")]
        [InlineData("/a//b")]
        public void AddEndpoint_WhenPathHasEmptyOrDotSegment_ThrowsArgumentException(string path)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("main", path, e => e.AddHandler(new NoopReportHandler()))));

            Assert.Equal("path", exception.ParamName);
            Assert.Contains("must not contain empty, '.' or '..' segments", exception.Message, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("/", "/")]
        [InlineData("/r/", "/r/")]
        [InlineData("/a.b/..c/...", "/a.b/..c/...")]
        [InlineData("/r*", "/r*")]
        public async Task LocalEndpoint_WithLiteralPath_ReceivesReportsAtAdvertisedPath(string declared, string advertised)
        {
            RecordingReportHandler handler = new();
            using HttpResponseMessage header = await ReportingTestHost.GetAsync(s => s.AddReporting(r => r.AddEndpoint("main", declared, e => e.AddHandler(new NoopReportHandler()))));
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", declared, e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, advertised, ReceiverTestHost.Reports(Body));

            Assert.Equal($"main=\"{advertised}\"", ReportingTestHost.Header(header));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }
    }
}