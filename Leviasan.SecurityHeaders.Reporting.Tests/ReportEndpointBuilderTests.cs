using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class ReportEndpointBuilderTests
    {
        private sealed class Counter
        {
            public int Value;
        }

        private sealed class DependentHandler(Counter counter) : IReportHandler
        {
            public string Type => "x";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                _ = Interlocked.Increment(ref counter.Value);
                return ValueTask.CompletedTask;
            }
        }

        private static void Configure(Action<ReportEndpointBuilder> configure)
            => new ServiceCollection().AddReporting(r => r.AddEndpoint("main", "/r", e => configure(e.AddHandler(new NoopReportHandler()))));

        [Fact]
        public void WithOrigins_WhenArrayIsNull_ThrowsArgumentNullException()
        {
            ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => Configure(e => e.WithOrigins(null!)));

            Assert.Equal("origins", exception.ParamName);
        }

        [Fact]
        public void WithOrigins_WhenElementIsNull_ThrowsArgumentNullException()
        {
            ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => Configure(e => e.WithOrigins("https://app.example", null!)));

            Assert.Equal("origins", exception.ParamName);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("*")]
        public void WithOrigins_WhenElementIsEmptyWhiteSpaceOrWildcard_ThrowsArgumentException(string origin)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => Configure(e => e.WithOrigins("https://app.example", origin)));

            Assert.Equal("origins", exception.ParamName);
        }

        [Fact]
        public void WithOrigins_WhenElementIsInvalid_AddsNoOrigin()
            => Configure(e =>
            {
                _ = Assert.Throws<ArgumentException>(() => e.WithOrigins("https://app.example", ""));
                _ = e.AllowAnyOrigin();
            });

        [Fact]
        public void WithOrigins_WhenEmpty_AddsNoOrigin()
            => Configure(e => e.WithOrigins().AllowAnyOrigin());

        [Fact]
        public void AllowAnyOrigin_AfterWithOrigins_ThrowsInvalidOperationException()
            => Assert.Throws<InvalidOperationException>(() => Configure(e => e.WithOrigins("https://app.example").AllowAnyOrigin()));

        [Fact]
        public void WithOrigins_AfterAllowAnyOrigin_ThrowsInvalidOperationException()
            => Assert.Throws<InvalidOperationException>(() => Configure(e => e.AllowAnyOrigin().WithOrigins("https://app.example")));

        [Fact]
        public async Task WithOrigins_WithSeveralOrigins_AcceptsEachAndRejectsOthers()
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.WithOrigins("https://a.example", "https://b.example").WithOrigins("https://c.example").AddHandler(handler)));

            foreach (string origin in new[] { "https://a.example", "https://b.example", "https://c.example" })
            {
                HttpResponseMessage accepted = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}}]"""), origin);
                Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
            }
            HttpResponseMessage rejected = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}}]"""), "https://d.example");

            Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            Assert.Equal(3, handler.Received.Count);
        }

        [Fact]
        public void AddHandler_WhenInstanceIsNull_ThrowsArgumentNullException()
            => Assert.Throws<ArgumentNullException>(() => Configure(e => e.AddHandler(null!)));

        [Fact]
        public void FluentMethods_ReturnSameBuilder()
        {
            Configure(e =>
            {
                Assert.Same(e, e.WithOrigins("https://a.example"));
                Assert.Same(e, e.WithOrigins("https://b.example", "https://c.example"));
                Assert.Same(e, e.WithMaxBodySize(1));
                Assert.Same(e, e.WithMaxReports(1));
                Assert.Same(e, e.SetPreflightMaxAge(TimeSpan.FromMinutes(1)));
                Assert.Same(e, e.AddHandler(new NoopReportHandler()));
                Assert.Same(e, e.AddHandler<NoopReportHandler>());
            });
        }

        [Fact]
        public async Task AllowAnyOrigin_CalledTwice_AcceptsAnyOrigin()
        {
            RecordingReportHandler handler = new();
            using IHost host = await ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AllowAnyOrigin().AllowAnyOrigin().AddHandler(handler)));

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}}]"""), "https://anything.example");

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            _ = Assert.Single(handler.Received);
        }

        [Fact]
        public async Task AddHandlerGeneric_ResolvesConstructorDependenciesFromServices()
        {
            Counter counter = new();
            using IHost host = await ReceiverTestHost.StartAsync(
                r => r.AddEndpoint("main", "/r", e => e.AddHandler<DependentHandler>()),
                services => services.AddSingleton(counter));

            HttpResponseMessage response = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports("""[{"type":"x","body":{}},{"type":"x","body":null}]"""));

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Assert.Equal(2, counter.Value);
        }

        [Fact]
        public async Task AddHandlerGeneric_WhenDependencyIsMissing_ThrowsOnPipelineBuild()
            => await Assert.ThrowsAsync<InvalidOperationException>(() => ReceiverTestHost.StartAsync(r => r.AddEndpoint("main", "/r", e => e.AddHandler<DependentHandler>())));
    }
}
