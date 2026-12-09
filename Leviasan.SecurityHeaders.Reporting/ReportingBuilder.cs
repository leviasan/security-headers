using System;
using System.Linq;
using Leviasan.SecurityHeaders.Reporting.Internal;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Provides a builder for configuring reporting endpoints and registering them with the service collection.
    /// </summary>
    /// <param name="services">The service collection used to register reporting services.</param>
    /// <exception cref="ArgumentNullException">The <paramref name="services"/> parameter is <see langword="null"/>.</exception>
    public sealed class ReportingBuilder(IServiceCollection services)
    {
        /// <summary>
        /// Gets the service collection used to register reporting services.
        /// </summary>
        public IServiceCollection Services { get; } = services ?? throw new ArgumentNullException(nameof(services));

        /// <summary>
        /// Declares a local endpoint that is advertised in <c>Reporting-Endpoints</c> and served at <paramref name="path"/>.
        /// </summary>
        /// <param name="name">The endpoint name.</param>
        /// <param name="path">The path at which reports are received.</param>
        /// <param name="configure">The endpoint configuration; must add at least one report handler.</param>
        /// <exception cref="ArgumentException">
        /// The <paramref name="name"/> is empty or whitespace, or <paramref name="path"/> is empty (including a <see langword="null"/> string converted to <see cref="PathString"/>).
        /// -or- The <paramref name="name"/> is not a valid RFC 9651 key.
        /// -or- The <paramref name="path"/> does not start with <c>/</c> (thrown by the <see cref="PathString"/> conversion).
        /// </exception>
        /// <exception cref="ArgumentNullException">The <paramref name="name"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">
        /// The endpoint with the same <paramref name="name"/> or <paramref name="path"/> is already declared.
        /// -or- No report handler is added by <paramref name="configure"/>.
        /// </exception>
        public ReportingBuilder AddEndpoint(string name, PathString path, Action<ReportEndpointBuilder> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            ReportingEndpoint endpoint = new(name, path); // ArgumentException + ArgumentNullException
            EnsureUniquePath(path); // InvalidOperationException
            EnsureUniqueName(name); // InvalidOperationException

            ReportEndpointBuilder builder = new();
            configure.Invoke(builder);
            LocalDescriptor descriptor = builder.Build(endpoint); // InvalidOperationException
            _ = Services.AddSingleton<ReportingEndpointDescriptor>(descriptor);
            return this;
        }
        /// <summary>
        /// Declares an external endpoint that is only advertised in <c>Reporting-Endpoints</c>.
        /// </summary>
        /// <param name="name">The endpoint name.</param>
        /// <param name="path">An absolute potentially trustworthy URL or a relative reference.</param>
        /// <exception cref="ArgumentException">
        /// The <paramref name="name"/> or <paramref name="path"/> is empty or whitespace.
        /// -or- The <paramref name="name"/> is not a valid RFC 9651 key.
        /// -or- The <paramref name="path"/> is not a valid URL reference.
        /// -or- An absolute <paramref name="path"/> is not potentially trustworthy.
        /// </exception>
        /// <exception cref="ArgumentNullException">The <paramref name="name"/> or <paramref name="path"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The endpoint with the same <paramref name="name"/> is already declared.</exception>
        public ReportingBuilder AddExternalEndpoint(string name, string path)
        {
            ReportingEndpoint endpoint = new(name, path); // ArgumentException + ArgumentNullException
            EnsureUniqueName(name); // InvalidOperationException
            _ = Services.AddSingleton<ReportingEndpointDescriptor>(new ExternalDescriptor(endpoint));
            return this;
        }
        /// <summary>
        /// Validates that no local endpoint is already declared at the specified path.
        /// </summary>
        /// <param name="path">The path to validate for uniqueness.</param>
        /// <exception cref="InvalidOperationException">A local endpoint is already declared at <paramref name="path"/>.</exception>
        private void EnsureUniquePath(PathString path)
        {
            if (Services.Any(x => x.ImplementationInstance is LocalDescriptor local && local.Path == path))
            {
                throw new InvalidOperationException($"A local endpoint is already declared at '{path}'");
            }
        }
        /// <summary>
        /// Validates that no reporting endpoint with the same name is already registered.
        /// </summary>
        /// <param name="name">The name of the reporting endpoint to validate for uniqueness.</param>
        /// <exception cref="InvalidOperationException">The reporting endpoint with the same <paramref name="name"/> is already declared.</exception>
        private void EnsureUniqueName(string name)
        {
            if (Services.Any(x => x.ServiceType == typeof(ReportingEndpointDescriptor) && string.Equals(((ReportingEndpointDescriptor)x.ImplementationInstance!).Endpoint.Name, name, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"A reporting endpoint named '{name}' is already declared");
            }
        }
    }
}