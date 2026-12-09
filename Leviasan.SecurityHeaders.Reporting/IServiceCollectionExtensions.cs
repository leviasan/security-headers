using System;
using Microsoft.Extensions.DependencyInjection;

namespace Leviasan.SecurityHeaders.Reporting
{
    /// <summary>
    /// Provides extension methods to register reporting services.
    /// </summary>
    public static class IServiceCollectionExtensions
    {
        /// <summary>
        /// Adds reporting services to the service collection.
        /// </summary>
        /// <remarks>Also adds the framework CORS services (<see cref="CorsServiceCollectionExtensions.AddCors(IServiceCollection)"/>) used by the CORS middleware to apply the policy of the endpoints.</remarks>
        /// <param name="services">The service collection to add reporting services to.</param>
        /// <param name="configure">The action that configures reporting by using a <see cref="ReportingBuilder"/>.</param>
        /// <returns>The same <see cref="IServiceCollection"/> instance so that additional calls can be chained.</returns>
        /// <exception cref="ArgumentNullException">The <paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
        public static IServiceCollection AddReporting(this IServiceCollection services, Action<ReportingBuilder> configure)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configure);
            configure.Invoke(new ReportingBuilder(services.AddCors()));
            return services;
        }
    }
}