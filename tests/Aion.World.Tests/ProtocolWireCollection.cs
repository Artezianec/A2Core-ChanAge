using Xunit;

namespace Aion.World.Tests;

/// <summary>Serializes tests that pin <see cref="Aion.Core.ClientProtocolRuntime"/> or <see cref="Aion.Protocol.Native.WireContext"/>.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProtocolWireCollection
{
    public const string Name = nameof(ProtocolWireCollection);
}