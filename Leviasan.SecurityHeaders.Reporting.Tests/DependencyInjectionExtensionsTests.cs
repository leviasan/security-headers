using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class DependencyInjectionExtensionsTests
    {
        [Fact]
        public void AddReporting_WhenServicesIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() =>
                IServiceCollectionExtensions.AddReporting(null!, _ => { }));

        [Fact]
        public void AddReporting_WhenConfigureIsNull_ThrowsArgumentNullException()
        {
            ServiceCollection services = new();
            _ = Assert.Throws<ArgumentNullException>(() => services.AddReporting(null!));
        }

        [Fact]
        public void AddReporting_WhenEndpointsDeclared_RegistersOneDescriptorEach()
        {
            ServiceCollection services = new();
            _ = services.AddReporting(r => r
                .AddEndpoint("local", "/r", e => e.AddHandler<NoopReportHandler>())
                .AddExternalEndpoint("main-endpoint", "https://example.com/csp-reports"));

            Assert.Equal(2, services.Count(d => d.ServiceType.Name == "ReportingEndpointDescriptor"));
        }

        [Fact]
        public void UseReportingEndpoints_WhenBuilderIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() =>
                IApplicationBuilderExtensions.UseReportingEndpoints(null!));

        [Fact]
        public void UseReportingEndpoints_WhenBuilderIsValid_RegistersMiddlewareAndReturnsBuilder()
        {
            ServiceCollection services = new();
            ApplicationBuilder appBuilder = new(services.BuildServiceProvider());

            IApplicationBuilder result = appBuilder.UseReportingEndpoints();

            Assert.Same(appBuilder, result);
        }
    }
}
