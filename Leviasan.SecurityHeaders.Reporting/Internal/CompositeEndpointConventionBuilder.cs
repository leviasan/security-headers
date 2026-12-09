using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Builder;

namespace Leviasan.SecurityHeaders.Reporting.Internal
{
    /// <summary>
    /// Represents an endpoint convention builder that forwards each convention to a set of underlying endpoint convention builders.
    /// </summary>
    /// <remarks>Conventions are forwarded to each builder in the order they appear in the collection.</remarks>
    /// <param name="builders">The endpoint convention builders that receive added conventions.</param>
    internal sealed class CompositeEndpointConventionBuilder(IReadOnlyList<IEndpointConventionBuilder> builders) : IEndpointConventionBuilder
    {
        /// <inheritdoc/>
        public void Add(Action<EndpointBuilder> convention)
        {
            foreach (IEndpointConventionBuilder builder in builders)
            {
                builder.Add(convention);
            }
        }
    }
}