using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportReceiverCompatibilityTests
    {
        private const string VendorMediaType = "application/vnd.test+json";
        private const string Origin = "https://app.example";

        private static ByteArrayContent Bytes(byte[] body, string mediaType = MediaTypeNames.ReportsJson)
        {
            ByteArrayContent content = new(body);
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return content;
        }

        private static byte[] WithBom(string json) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(json)];

        [Fact]
        public async Task Post_WhenBodyStartsWithUtf8Bom_AcceptsReports()
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", Bytes(WithBom("""[{"type":"x","age":3,"body":{"k":1}}]""")));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal(3, report.Age);
            Assert.Equal(1, report.Body.GetProperty("k").GetInt32());
        }

        [Fact]
        public async Task Post_WithHandlerDefinedMediaType_WhenBodyStartsWithUtf8Bom_AcceptsReport()
        {
            RecordingReportHandler handler = new("vendor", VendorMediaType);
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", Bytes(WithBom("""{"age":4,"message":"hi"}"""), VendorMediaType));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            ReportEnvelope report = Assert.Single(handler.Received);
            Assert.Equal(4, report.Age);
            Assert.Equal("hi", report.Body.GetProperty("message").GetString());
        }

        [Theory]
        [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
        [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, (byte)'[', (byte)']' })]
        [InlineData(new byte[] { (byte)' ', 0xEF, 0xBB, 0xBF, (byte)'[', (byte)']' })]
        [InlineData(new byte[] { 0xEF, 0xBB, (byte)'[', (byte)']' })]
        public async Task Post_WhenBomIsNotFollowedByJsonOrIsMisplaced_Returns400(byte[] body)
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", Bytes(body));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(handler.Received);
        }

        [Fact]
        public async Task Post_WhenBodyStartsWithUtf8Bom_StillEnforcesBodySizeLimit()
        {
            RecordingReportHandler handler = new();
            byte[] body = WithBom("[]");
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.WithMaxBodySize(body.Length - 1).AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", Bytes(body));

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        [Theory]
        [InlineData("12.7", 12)]
        [InlineData("12.0", 12)]
        [InlineData("0.5", 0)]
        [InlineData("-2.9", -2)]
        [InlineData("1e3", 1000)]
        [InlineData("1.5E+3", 1500)]
        [InlineData("9.2e18", 9_200_000_000_000_000_000)]
        [InlineData("9223372036854775807", long.MaxValue)]
        [InlineData("9.3e18", 0)]
        [InlineData("-9.3e18", 0)]
        [InlineData("1e400", 0)]
        public async Task Post_WhenAgeIsNotAnInt64Literal_TruncatesTowardZero(string age, long expected)
        {
            RecordingReportHandler standard = new();
            RecordingReportHandler vendor = new("vendor", VendorMediaType);
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler(standard).AddHandler(vendor)));

            using HttpResponseMessage standardResponse = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports($$$"""[{"type":"x","age":{{{age}}},"body":{}}]"""));
            using HttpResponseMessage vendorResponse = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports($$"""{"age":{{age}}}""", VendorMediaType));

            Assert.Equal(HttpStatusCode.NoContent, standardResponse.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, vendorResponse.StatusCode);
            Assert.Equal(expected, Assert.Single(standard.Received).Age);
            Assert.Equal(expected, Assert.Single(vendor.Received).Age);
        }

        [Fact]
        public async Task Preflight_IsAnsweredByFrameworkWithoutReachingHandlers()
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.WithOrigins(Origin).AddHandler(handler)));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(Origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
            Assert.Empty(handler.Received);
        }

        [Fact]
        public async Task OptionsWithoutPreflightHeaders_Returns405WithoutPreflightHeaders()
        {
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.WithOrigins(Origin).AddHandler(new NoopReportHandler())));

            using HttpResponseMessage withoutOrigin = await ReceiverTestHost.SendAsync(host, HttpMethod.Options, "/r");
            using HttpResponseMessage withoutRequestMethod = await ReceiverTestHost.SendAsync(host, HttpMethod.Options, "/r", origin: Origin);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, withoutOrigin.StatusCode);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, withoutRequestMethod.StatusCode);
            Assert.Equal("POST", Assert.Single(withoutOrigin.Content.Headers.Allow));
            Assert.Equal("POST", Assert.Single(withoutRequestMethod.Content.Headers.Allow));
            Assert.False(withoutOrigin.Headers.Contains("Access-Control-Allow-Methods"));
            Assert.False(withoutRequestMethod.Headers.Contains("Access-Control-Allow-Methods"));
        }

        [Fact]
        public async Task WithUserRequireCors_PreflightAndPostUseUserPolicy()
        {
            RecordingReportHandler handler = new();
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(s =>
                {
                    _ = s.AddRouting();
                    _ = s.AddCors(o => o.AddPolicy("reports", p => p.WithOrigins(Origin).WithMethods("POST").WithHeaders("Content-Type")));
                    _ = s.AddReporting(r => r.AddEndpoint("main", "/r", e => e.WithOrigins(Origin).AddHandler(handler)));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(e => e.MapReportReceivers().RequireCors("reports"));
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);

            using HttpResponseMessage preflight = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);
            using HttpResponseMessage post = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}}]"""), Origin);

            Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
            Assert.Equal(Origin, Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal(HttpStatusCode.NoContent, post.StatusCode);
            Assert.Equal(Origin, Assert.Single(post.Headers.GetValues("Access-Control-Allow-Origin")));
            _ = Assert.Single(handler.Received);
            await host.StopAsync(TestContext.Current.CancellationToken);
            host.Dispose();
        }
    }
}
