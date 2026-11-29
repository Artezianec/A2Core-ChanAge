using Aion.Core;

namespace Aion.Protocol.Native;

/// <summary>
/// Chooses 2.0.13 vs 2.0.9 wire layouts from server client-protocol pin and per-connection handshake.
/// Pinned 2.0.9 must never emit 2.0.13 bodies even if another subsystem left <see cref="WireContext"/> on V213.
/// </summary>
public static class ProtocolWireProfile
{
  public static bool Uses2013GameWire =>
    ClientProtocolRuntime.Current.UsesOfficial2013Wire
    || ClientProtocolRuntime.Current.Kind == ClientProtocolKind.Auto && WireContext.Current == WireVersion.V213;
}