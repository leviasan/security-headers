using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportingBuilderTests
    {
        private sealed class NoopHandler : IReportHandler
        {
            public string Type => "x";
            public ValueTask HandleAsync(ReportEnvelope report, Microsoft.AspNetCore.Http.HttpContext context, CancellationToken cancellationToken)
                => ValueTask.CompletedTask;
        }

        [Fact]
        public async Task AddReporting_RegistersLocalAndExternalEndpoints()
        {
            HttpResponseMessage response = await ReportingTestHost.GetAsync(services => services.AddReporting(r => r
                .AddEndpoint("csp", "/reports/csp", e => e.AddHandler<NoopHandler>())
                .AddExternalEndpoint("vendor", "https://reports.example.com/r")));

            string? header = ReportingTestHost.Header(response);
            Assert.Contains("csp=\"/reports/csp\"", header);
            Assert.Contains("vendor=\"https://reports.example.com/r\"", header);
        }

        [Fact]
        public void AddEndpoint_WhenNameDuplicated_Throws()
            => Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddEndpoint("a", "/one", e => e.AddHandler<NoopHandler>())
                .AddEndpoint("a", "/two", e => e.AddHandler<NoopHandler>())));

        [Fact]
        public void AddEndpoint_WhenPathDuplicated_Throws()
            => Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddEndpoint("a", "/one", e => e.AddHandler<NoopHandler>())
                .AddEndpoint("b", "/one", e => e.AddHandler<NoopHandler>())));

        [Fact]
        public void AddEndpoint_WhenPathEmpty_Throws()
            => Assert.Throws<ArgumentException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", default, e => e.AddHandler<NoopHandler>())));

        [Fact]
        public void AddEndpoint_WhenConfigureIsNull_Throws()
            => Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/one", null!)));

        [Fact]
        public void AddEndpoint_WhenNoHandlerAdded_Throws()
            => Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint("a", "/one", _ => { })));

        [Fact]
        public void AddEndpoint_WhenNoHandlerAdded_DoesNotRegisterDescriptor()
        {
            ServiceCollection services = new();
            _ = Assert.Throws<InvalidOperationException>(() => services.AddReporting(r => r.AddEndpoint("a", "/one", e => e.AllowAnyOrigin())));
            Assert.DoesNotContain(services, d => d.ServiceType.Name == "ReportingEndpointDescriptor");
        }

        [Fact]
        public void AddReporting_WhenConfigureIsNull_Throws()
            => Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddReporting(null!));

        [Fact]
        public void Constructor_WhenServicesIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => new ReportingBuilder(null!));

        [Fact]
        public void Constructor_ExposesServices()
        {
            ServiceCollection services = new();

            Assert.Same(services, new ReportingBuilder(services).Services);
        }

        [Fact]
        public void AddMethods_ReturnSameBuilder()
        {
            ReportingBuilder builder = new(new ServiceCollection());

            Assert.Same(builder, builder.AddEndpoint("a", "/a", e => e.AddHandler<NoopHandler>()));
            Assert.Same(builder, builder.AddExternalEndpoint("b", "https://reports.example/b"));
        }

        [Fact]
        public void AddEndpoint_WhenNameIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddReporting(r => r.AddEndpoint(null!, "/one", e => e.AddHandler<NoopHandler>())));

        [Fact]
        public void AddExternalEndpoint_WhenNameOrPathIsNull_ThrowsArgumentNullException()
        {
            _ = Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddReporting(r => r.AddExternalEndpoint(null!, "https://reports.example/r")));
            _ = Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddReporting(r => r.AddExternalEndpoint("a", null!)));
        }

        [Fact]
        public void AddEndpoint_WhenPathDiffersOnlyByCase_Throws()
            => Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddEndpoint("a", "/One", e => e.AddHandler<NoopHandler>())
                .AddEndpoint("b", "/one", e => e.AddHandler<NoopHandler>())));

        [Fact]
        public void Endpoints_WhenNameIsSharedBetweenLocalAndExternal_Throws()
        {
            _ = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddEndpoint("a", "/one", e => e.AddHandler<NoopHandler>())
                .AddExternalEndpoint("a", "https://reports.example/r")));
            _ = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddReporting(r => r
                .AddExternalEndpoint("a", "https://reports.example/r")
                .AddEndpoint("a", "/one", e => e.AddHandler<NoopHandler>())));
        }

        [Fact]
        public void AddEndpoint_WhenConfigureThrows_DoesNotRegisterDescriptor()
        {
            ServiceCollection services = new();

            _ = Assert.Throws<ArgumentOutOfRangeException>(() => services.AddReporting(r => r.AddEndpoint("a", "/one", e => e.AddHandler<NoopHandler>().WithMaxReports(0))));
            Assert.DoesNotContain(services, d => d.ServiceType.Name == "ReportingEndpointDescriptor");
        }
    }
}
