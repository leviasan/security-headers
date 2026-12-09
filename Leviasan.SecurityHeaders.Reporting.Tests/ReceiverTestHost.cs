using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    /// <summary>
    /// Records every report it receives.
    /// </summary>
    /// <param name="type">The report type handled by this instance.</param>
    /// <param name="mediaType">The media type handled by this instance.</param>
    internal sealed class RecordingReportHandler(string type = "x", string mediaType = MediaTypeNames.ReportsJson) : IReportHandler
    {
        private readonly List<ReportEnvelope> _received = [];

        public string Type => type;

        public string MediaType => mediaType;

        public IReadOnlyList<ReportEnvelope> Received
        {
            get
            {
                lock (_received)
                {
                    return [.. _received];
                }
            }
        }

        public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
        {
            lock (_received)
            {
                _received.Add(report);
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Starts a test server that receives reports through <see cref="IApplicationBuilderExtensions.MapReportReceivers"/>,
    /// with <see cref="CorsMiddlewareExtensions.UseCors(IApplicationBuilder)"/> between routing and the endpoints.
    /// </summary>
    internal static class ReceiverTestHost
    {
        public static async Task<IHost> StartAsync(
            Action<ReportingBuilder> configure,
            Action<IServiceCollection>? services = null,
            Action<IEndpointConventionBuilder>? conventions = null)
        {
            IHost host = new HostBuilder().ConfigureWebHost(web =>
            {
                _ = web.UseTestServer();
                _ = web.ConfigureServices(s =>
                {
                    _ = s.AddRouting();
                    _ = s.AddReporting(configure);
                    services?.Invoke(s);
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
            await host.StartAsync(TestContext.Current.CancellationToken);
            return host;
        }

        public static StringContent Reports(string json, string mediaType = MediaTypeNames.ReportsJson)
            => new(json, Encoding.UTF8, new MediaTypeHeaderValue(mediaType));

        public static async Task<HttpResponseMessage> SendAsync(IHost host, HttpMethod method, string path, HttpContent? content = null, string? origin = null)
        {
            using HttpClient client = host.GetTestClient();
            using HttpRequestMessage request = new(method, path) { Content = content };
            if (origin is not null)
            {
                _ = request.Headers.TryAddWithoutValidation("Origin", origin);
            }
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Sends a CORS preflight request as a browser does before a cross-origin report delivery.
        /// </summary>
        public static async Task<HttpResponseMessage> PreflightAsync(IHost host, string path, string origin)
        {
            using HttpClient client = host.GetTestClient();
            using HttpRequestMessage request = new(HttpMethod.Options, path);
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "content-type");
            return await client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }
}
