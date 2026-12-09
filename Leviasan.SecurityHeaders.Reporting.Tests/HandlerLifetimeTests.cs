using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Leviasan.SecurityHeaders.Reporting.Tests
{
    public sealed class HandlerLifetimeTests
    {
        private const string Body = """[{"type":"x","age":0,"url":"https://app.example/","user_agent":"ua","body":{}}]""";

        private sealed class ScopedDependency;

        private sealed class Recorder
        {
            private readonly List<object> _items = [];

            public IReadOnlyList<object> Items
            {
                get
                {
                    lock (_items)
                    {
                        return [.. _items];
                    }
                }
            }

            public void Add(object item)
            {
                lock (_items)
                {
                    _items.Add(item);
                }
            }
        }

        private sealed class ScopedConstructorHandler(ScopedDependency dependency) : IReportHandler
        {
            public string Type => "x";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                _ = dependency;
                return ValueTask.CompletedTask;
            }
        }

        private sealed class RequestScopedHandler(Recorder recorder) : IReportHandler
        {
            public string Type => "x";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                recorder.Add(context.RequestServices.GetRequiredService<ScopedDependency>());
                return ValueTask.CompletedTask;
            }
        }

        private sealed class InstanceRecordingHandler(Recorder recorder) : IReportHandler
        {
            public string Type => "x";

            public ValueTask HandleAsync(ReportEnvelope report, HttpContext context, CancellationToken cancellationToken)
            {
                recorder.Add(this);
                return ValueTask.CompletedTask;
            }
        }

        private static IHost CreateHost(Action<ReportEndpointBuilder> configure)
        {
            return new HostBuilder()
                .UseDefaultServiceProvider(o => o.ValidateScopes = true)
                .ConfigureWebHost(web =>
                {
                    _ = web.UseTestServer();
                    _ = web.ConfigureServices(s =>
                    {
                        _ = s.AddRouting();
                        _ = s.AddSingleton<Recorder>();
                        _ = s.AddScoped<ScopedDependency>();
                        _ = s.AddReporting(r => r.AddEndpoint("main", "/r", configure));
                    });
                    _ = web.Configure(app =>
                    {
                        _ = app.UseRouting();
                        _ = app.UseCors();
                        _ = app.UseEndpoints(e => e.MapReportReceivers());
                    });
                })
                .Build();
        }

        [Fact]
        public async Task AddHandlerOfT_WithScopedConstructorDependency_FailsAtStartupWithScopeValidation()
        {
            using IHost host = CreateHost(e => e.AddHandler<ScopedConstructorHandler>());

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(TestContext.Current.CancellationToken));

            Assert.Contains(nameof(ScopedDependency), exception.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task AddHandlerOfT_ResolvingScopedServiceFromRequestServices_GetsInstancePerRequest()
        {
            using IHost host = CreateHost(e => e.AddHandler<RequestScopedHandler>());
            await host.StartAsync(TestContext.Current.CancellationToken);

            using HttpResponseMessage first = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(Body));
            using HttpResponseMessage second = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(Body));

            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
            IReadOnlyList<object> resolved = host.Services.GetRequiredService<Recorder>().Items;
            Assert.Equal(2, resolved.Count);
            Assert.All(resolved, x => Assert.IsType<ScopedDependency>(x));
            Assert.NotSame(resolved[0], resolved[1]);
        }

        [Fact]
        public async Task AddHandlerOfT_CreatesOneInstanceForApplicationLifetime()
        {
            using IHost host = CreateHost(e => e.AddHandler<InstanceRecordingHandler>());
            await host.StartAsync(TestContext.Current.CancellationToken);

            using HttpResponseMessage first = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(Body));
            using HttpResponseMessage second = await ReceiverTestHost.SendAsync(host, HttpMethod.Post, "/r", ReceiverTestHost.Reports(Body));

            IReadOnlyList<object> handlers = host.Services.GetRequiredService<Recorder>().Items;
            Assert.Equal(2, handlers.Count);
            Assert.Same(handlers[0], handlers[1]);
        }
    }
}
