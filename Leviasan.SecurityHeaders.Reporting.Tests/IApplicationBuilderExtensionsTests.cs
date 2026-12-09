using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class IApplicationBuilderExtensionsTests
    {
        private sealed class MarkerMetadata;

        private const string Report = """[{"type":"x","body":{}}]""";

        [Fact]
        public void MapReportReceivers_WhenEndpointsIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => IApplicationBuilderExtensions.MapReportReceivers(null!));

        [Fact]
        public async Task Receivers_WithSeveralLocalEndpoints_DispatchToHandlersOfTheTargetEndpointOnly()
        {
            RecordingReportHandler first = new();
            RecordingReportHandler second = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r
                .AddEndpoint("first", "/reports/first", e => e.AddHandler(first))
                .AddEndpoint("second", "/reports/second", e => e.AddHandler(second)));

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/reports/second", ReceiverTestHost.Reports(Report));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Empty(first.Received);
            _ = Assert.Single(second.Received);
        }

        [Fact]
        public async Task Receivers_WithOnlyExternalEndpoints_DoNotServeAnyPath()
        {
            using IHost host = await ReceiverTestHost.StartAsync(r => r
                .AddExternalEndpoint("relative", "/reports")
                .AddExternalEndpoint("absolute", "https://reports.example/r"));

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/reports", ReceiverTestHost.Reports(Report));

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task MapReportReceivers_AppliesConventionsToEveryMappedEndpoint()
        {
            using IHost host = await ReceiverTestHost.StartAsync(
                r => r
                    .AddEndpoint("first", "/reports/first", e => e.AddHandler(new NoopReportHandler()))
                    .AddEndpoint("second", "/reports/second", e => e.AddHandler(new NoopReportHandler()))
                    .AddExternalEndpoint("vendor", "https://reports.example/r"),
                conventions: builder => builder.WithMetadata(new MarkerMetadata()));

            IReadOnlyList<Endpoint> endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

            Assert.Equal(2, endpoints.Count);
            Assert.All(endpoints, endpoint => Assert.NotNull(endpoint.Metadata.GetMetadata<MarkerMetadata>()));
            Assert.Equal(
                new[] { "/reports/first", "/reports/second" },
                endpoints.Cast<RouteEndpoint>().Select(x => x.RoutePattern.RawText).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task MapReportReceivers_WithoutLocalEndpoints_ReturnsBuilderThatAcceptsConventions()
        {
            bool invoked = false;
            using IHost host = await ReceiverTestHost.StartAsync(
                r => r.AddExternalEndpoint("vendor", "https://reports.example/r"),
                conventions: builder =>
                {
                    Assert.NotNull(builder);
                    builder.Add(_ => invoked = true);
                });

            Assert.Empty(host.Services.GetRequiredService<EndpointDataSource>().Endpoints);
            Assert.False(invoked);
        }
    }
}
