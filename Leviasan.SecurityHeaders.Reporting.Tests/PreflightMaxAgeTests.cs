using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class PreflightMaxAgeTests
    {
        private const string Origin = "https://app.example";
        private const string Body = """[{"type":"x","age":0,"url":"https://app.example/","user_agent":"ua","body":{}}]""";

        private static Task<IHost> StartAsync(Action<ReportEndpointBuilder> configure)
            => ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => configure(e.AddHandler(new NoopReportHandler()))));

        private static string? MaxAge(HttpResponseMessage response)
            => response.Headers.TryGetValues("Access-Control-Max-Age", out IEnumerable<string>? values) ? Assert.Single(values) : null;

        [Theory]
        [InlineData(600d, "600")]
        [InlineData(1d, "1")]
        [InlineData(1.9d, "1")]
        [InlineData(7200.999d, "7200")]
        [InlineData(86400d, "86400")]
        public async Task Preflight_WithAllowedOrigin_WritesWholeSeconds(double seconds, string expected)
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromSeconds(seconds)));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(expected, MaxAge(response));
            Assert.Equal(Origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task Preflight_WithAnyOrigin_WritesMaxAge()
        {
            using IHost host = await StartAsync(e => e.AllowAnyOrigin().SetPreflightMaxAge(TimeSpan.FromMinutes(10)));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", "https://other.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("600", MaxAge(response));
            Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        }

        [Fact]
        public async Task Preflight_WhenNotConfigured_OmitsMaxAge()
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(MaxAge(response));
            Assert.Equal("POST", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Methods")));
        }

        [Fact]
        public async Task Options_WithoutOrigin_Returns405WithoutMaxAge()
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromMinutes(10)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Options, "/r");

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
            Assert.Equal("POST", Assert.Single(response.Content.Headers.Allow));
            Assert.Null(MaxAge(response));
        }

        [Fact]
        public async Task Preflight_WithDisallowedOrigin_Returns204WithoutCorsHeaders()
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromMinutes(10)));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", "https://evil.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(MaxAge(response));
            Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
        }

        [Fact]
        public async Task Post_DoesNotWriteMaxAge()
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromMinutes(10)));

            using HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(Body), Origin);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Null(MaxAge(response));
        }

        [Fact]
        public async Task Preflight_WithUserRequireCors_OverridesEndpointPolicy()
        {
            using IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddCors(o => o.AddPolicy("reports", p => p.WithOrigins(Origin).WithMethods("POST").WithHeaders("Content-Type").SetPreflightMaxAge(TimeSpan.FromHours(2))));
                    _ = services.AddReporting(r => r.AddEndpoint("main", "/r", e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromMinutes(1)).AddHandler(new NoopReportHandler())));
                });
                _ = web.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseCors();
                    _ = app.UseEndpoints(e => e.MapReportReceivers().RequireCors("reports"));
                });
            }).Build();
            await host.StartAsync(TestContext.Current.CancellationToken);

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal("7200", MaxAge(response));
        }

        [Theory]
        [InlineData(0d)]
        [InlineData(0.999d)]
        [InlineData(-1d)]
        public void SetPreflightMaxAge_WhenLessThanOneSecond_ThrowsArgumentOutOfRangeException(double seconds)
        {
            ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
                () => new ServiceCollection().AddReporting(r => r.AddEndpoint("main", "/r", e => e.SetPreflightMaxAge(TimeSpan.FromSeconds(seconds)).AddHandler(new NoopReportHandler()))));

            Assert.Equal("maxAge", exception.ParamName);
        }

        [Fact]
        public async Task SetPreflightMaxAge_CalledTwice_LastValueWins()
        {
            using IHost host = await StartAsync(e => e.WithOrigins(Origin).SetPreflightMaxAge(TimeSpan.FromHours(1)).SetPreflightMaxAge(TimeSpan.FromSeconds(30)));

            using HttpResponseMessage response = await ReceiverTestHost.PreflightAsync(host, "/r", Origin);

            Assert.Equal("30", MaxAge(response));
        }

        [Fact]
        public void SetPreflightMaxAge_ReturnsSameBuilder()
        {
            ReportEndpointBuilder? configured = null;
            ReportEndpointBuilder? returned = null;

            _ = new ServiceCollection().AddReporting(r => r.AddEndpoint("main", "/r", e =>
            {
                configured = e;
                returned = e.SetPreflightMaxAge(TimeSpan.FromMinutes(1));
                _ = e.AddHandler(new NoopReportHandler());
            }));

            Assert.NotNull(configured);
            Assert.Same(configured, returned);
        }
    }
}
