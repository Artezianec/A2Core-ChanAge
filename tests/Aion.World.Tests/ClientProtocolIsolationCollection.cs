using Xunit;

namespace Aion.World.Tests;

/// <summary>Serializes tests that mutate <see cref="Aion.Core.ClientProtocolRuntime"/>.</summary>
[CollectionDefinition(nameof(ClientProtocolIsolationCollection), DisableParallelization = true)]
public sealed class ClientProtocolIsolationCollection;