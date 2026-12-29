using System.Net;
using System.Text;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportReceiverEdgeCaseTests
    {
        private static Task<IHost> StartAsync(RecordingReportHandler handler, Action<ReportEndpointBuilder>? configure = null)
            => ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e =>
            {
                _ = e.AddHandler(handler);
                configure?.Invoke(e);
            }));

        private static string? Header(HttpResponseMessage response, string name)
            => response.Headers.TryGetValues(name, out IEnumerable<string>? values) ? string.Join(", ", values) : null;

        [Fact]
        public async Task OptionsWithoutOrigin_Returns405WithoutCorsHeaders()
        {
            using IHost host = await StartAsync(new RecordingReportHandler(), e => e.AllowAnyOrigin());

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Options, "/r");

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal(new[] { "POST" }, response.Content.Headers.Allow);
            Assert.Null(Header(response, "Access-Control-Allow-Origin"));
            Assert.Null(Header(response, "Access-Control-Allow-Methods"));
            Assert.Null(Header(response, "Access-Control-Allow-Headers"));
        }

        [Fact]
        public async Task PreflightFromDisallowedOrigin_Returns204WithoutAllowHeaders()
        {
            using IHost host = await StartAsync(new RecordingReportHandler(), e => e.WithOrigins("https://app.example"));

            HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", "https://evil.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(Header(response, "Access-Control-Allow-Origin"));
            Assert.Null(Header(response, "Access-Control-Allow-Methods"));
        }

        [Fact]
        public async Task SeveralOrigins_AllowedOrigin_SendsVaryOrigin()
        {
            using IHost host = await StartAsync(new RecordingReportHandler(), e => e.WithOrigins("https://app.example", "https://admin.example"));

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("[]"), "https://admin.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("https://admin.example", Header(response, "Access-Control-Allow-Origin"));
            Assert.Equal("Origin", Header(response, "Vary"));
        }

        [Fact]
        public async Task AnyOrigin_AcceptsCrossOriginWithFrameworkCorsHeaders()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler, e => e.AllowAnyOrigin());

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}}]"""), "https://other.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("*", Header(response, "Access-Control-Allow-Origin"));
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task OtherMethod_Returns405WithAllowHeader()
        {
            using IHost host = await StartAsync(new RecordingReportHandler());

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Put, "/r", ReceiverTestHost.Reports("[]"));

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal(new[] { "POST" }, response.Content.Headers.Allow);
        }

        [Theory]
        [InlineData("[1]")]
        [InlineData("[null]")]
        [InlineData("""["x"]""")]
        [InlineData("""[{"body":{}}]""")]
        [InlineData("""[{"type":1,"body":{}}]""")]
        [InlineData("""[{"type":null,"body":{}}]""")]
        [InlineData("""[{"type":"x"}]""")]
        [InlineData("""[{"type":"x","body":[]}]""")]
        [InlineData("""[{"type":"x","body":"text"}]""")]
        [InlineData("""[{"type":"x","body":1}]""")]
        [InlineData("""[2,null,"x"]""")]
        public async Task Post_WhenReportsAreMalformed_Returns204WithoutDispatch(string json)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(handler.Received);
        }

        [Theory]
        [InlineData("""{"type":"x","body":{}}""")]
        [InlineData("\"x\"")]
        [InlineData("")]
        public async Task Post_WhenBodyIsNotAnArray_Returns400WithoutDispatch(string json)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(handler.Received);
        }

        [Theory]
        [InlineData("""[{"type":"x","body":{}},2]""")]
        [InlineData("""[2,{"type":"x","body":{}}]""")]
        [InlineData("""[{"type":"x"},{"type":"x","body":{}},{"body":{}}]""")]
        public async Task Post_WhenSomeReportsAreMalformed_DispatchesTheOthers(string json)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task Post_WhenOptionalMembersAreAbsent_UsesDefaults()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{"k":1}}]"""));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal("x", report.Type);
            Assert.Equal(0, report.Age);
            Assert.Null(report.Url);
            Assert.Null(report.UserAgent);
            Assert.Equal(1, report.Body.GetProperty("k").GetInt32());
        }

        [Theory]
        [InlineData("true", "1", "false")]
        [InlineData("\"5\"", "null", "{}")]
        [InlineData("1e30", "[]", "2")]
        [InlineData("null", "{}", "null")]
        public async Task Post_WhenOptionalMembersHaveWrongTypes_UsesDefaults(string age, string url, string userAgent)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);
            string json = $$$"""[{"type":"x","age":{{{age}}},"url":{{{url}}},"user_agent":{{{userAgent}}},"body":{}}]""";

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal(0, report.Age);
            Assert.Null(report.Url);
            Assert.Null(report.UserAgent);
        }

        [Fact]
        public async Task Post_WhenSeveralReports_DispatchesMatchingOnesInOrder()
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);
            const string json = """
                [
                    {"type":"x","url":"https://a.example/1","body":{}},
                    {"type":"other","url":"https://a.example/2","body":{}},
                    {"type":"x","url":"https://a.example/3","body":null}
                ]
                """;

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(new string?[] { "https://a.example/1", "https://a.example/3" }, handler.Received.Select(x => x.Url));
        }

        [Theory]
        [InlineData("APPLICATION/REPORTS+JSON")]
        [InlineData("application/reports+json; charset=utf-8")]
        public async Task Post_WhenContentTypeDiffersInCaseOrHasParameters_IsAccepted(string contentType)
        {
            RecordingReportHandler handler = new();
            using IHost host = await StartAsync(handler);
            StringContent content = new("""[{"type":"x","body":{}}]""", Encoding.UTF8);
            _ = content.Headers.Remove("Content-Type");
            _ = content.Headers.TryAddWithoutValidation("Content-Type", contentType);

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", content);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task Post_WhenBodySizeIsAtLimit_IsAcceptedAndOneByteMoreIsRejected()
        {
            const string json = """[{"type":"x","body":{}}]""";
            int size = Encoding.UTF8.GetByteCount(json);
            RecordingReportHandler handler = new();
            using IHost atLimit = await StartAsync(handler, e => e.WithMaxBodySize(size));
            using IHost belowLimit = await StartAsync(new RecordingReportHandler(), e => e.WithMaxBodySize(size - 1));

            HttpResponseMessage accepted = await ReceiverTestHost.SendAsync(atLimit, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));
            HttpResponseMessage rejected = await ReceiverTestHost.SendAsync(belowLimit, HttpMethod.Post, "/r", ReceiverTestHost.Reports(json));

            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task Post_WhenReportCountIsAtLimit_AllAreDispatchedAndOneMoreIsDropped()
        {
            RecordingReportHandler atLimit = new();
            RecordingReportHandler overLimit = new();
            using IHost first = await StartAsync(atLimit, e => e.WithMaxReports(2));
            using IHost second = await StartAsync(overLimit, e => e.WithMaxReports(2));

            HttpResponseMessage accepted = await ReceiverTestHost.SendAsync(first, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{"n":1}},{"type":"x","body":{"n":2}}]"""));
            HttpResponseMessage truncated = await ReceiverTestHost.SendAsync(second, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{"n":1}},{"type":"x","body":{"n":2}},{"type":"x","body":{"n":3}}]"""));

            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, truncated.StatusCode);
            Assert.Equal(new[] { 1, 2 }, atLimit.Received.Select(static x => x.Body.GetProperty("n").GetInt32()));
            Assert.Equal(new[] { 1, 2 }, overLimit.Received.Select(static x => x.Body.GetProperty("n").GetInt32()));
        }

        [Fact]
        public async Task Post_WhenOnlyCustomMediaTypeHandlerIsRegistered_RejectsReportsJson()
        {
            RecordingReportHandler handler = new("custom", "application/custom+json");
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler(handler)));

            HttpResponseMessage rejected = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"custom","body":{}}]"""));
            HttpResponseMessage accepted = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""{"k":1}""", "application/custom+json"));

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, rejected.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal("custom", report.Type);
        }
    }
}
