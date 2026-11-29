using Aion.Core;
using Aion.Protocol.Native;
using Xunit;

namespace Aion.World.Tests;

/// <summary>2.0.13 keeps 0x3634 out of the entry burst but must send Kibelisks and nearby quest env objects after load.</summary>
[Collection(ProtocolWireCollection.Name)]
public sealed class V213EnvObjectAfterLoadTests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    const long Now = 1_760_010_500_000;
    const int KibeliskEnv = 1300671;
    const int SupplyChestEnv = 1300653;
    const int NoteEnv = 1400763;
    const int TriggerEnv = 1100001;

    static readonly long[] SupplyChestUniqueKeys = [313571859, 928938027, -2090960851];

    public V213EnvObjectAfterLoadTests()
    {
        previous = ClientProtocolRuntime.Current;
        previousWire = WireContext.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.13"));
        WireContext.Current = WireVersion.V213;
    }

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previous);
        WireContext.Current = previousWire;
    }

    static int? EnvObjId(byte[] packet)
    {
        if (GameSessionTestHelpers.Op(packet) != 0x3634 || packet.Length < 8) return null;
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        var kind = reader.U8();
        if (kind == 4)
        {
            _ = reader.U8();
            return reader.I32();
        }
        if (kind == 1)
        {
            _ = reader.U8();
            return reader.I32();
        }
        return null;
    }

    static long? EnvObjUniqueKey(byte[] packet)
    {
        if (GameSessionTestHelpers.Op(packet) != 0x3634 || packet.Length < 8) return null;
        var reader = new PacketReader(packet) { Offset = 2 };
        _ = reader.Varint();
        if (reader.U8() != 4) return null;
        _ = reader.U8();
        _ = reader.I32();
        _ = reader.F32();
        _ = reader.F32();
        _ = reader.F32();
        _ = reader.I32();
        _ = reader.F32();
        _ = reader.U8();
        _ = reader.U8();
        _ = reader.U8();
        _ = reader.I64();
        reader.Offset += 8;
        return reader.I32();
    }

    static bool Any3634(IEnumerable<byte[]> packets) =>
        packets.Any(p => GameSessionTestHelpers.Op(p) == 0x3634);

    static async Task<GameSession> SelectIshalgenAsync(FakeCharacterStore store, Vector3d at)
    {
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        var wireId = store.States[0].WireId;
        var select = new PacketWriter().U16(0x83A9)
            .I32((int)at.X).I32((int)at.Y).I32((int)at.Z)
            .I32(1100)
            .Varint(wireId)
            .ToArray();
        var stage1 = await session.HandleAsync(select, Now + 100);
        Assert.DoesNotContain(stage1, p => GameSessionTestHelpers.Op(p) == 0x3634);
        return session;
    }

    static async Task<List<byte[]>> SelectIshalgenAndLoadAsync(FakeCharacterStore store, Vector3d at)
    {
        var session = await SelectIshalgenAsync(store, at);
        return await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 150);
    }

    static async Task AssertNoEnvSpawnsDuringPreLoadTicksAsync(GameSession session, long selectAt)
    {
        foreach (var tickAt in new[] { selectAt + 300, selectAt + 600, selectAt + 900, selectAt + 1200 })
        {
            var tick = await session.TickAsync(tickAt);
            Assert.False(Any3634(tick), $"0x3634 must not be sent before load complete (tick at {tickAt})");
        }
    }

    static void AssertIshalgenEntryEnvObjects(IEnumerable<byte[]> packets)
    {
        var spawns = packets.Where(p => GameSessionTestHelpers.Op(p) == 0x3634).ToList();
        var envIds = spawns.Select(EnvObjId).Where(i => i.HasValue).Select(i => i!.Value).ToList();
        Assert.Contains(envIds, id => id == KibeliskEnv);
        Assert.Contains(envIds, id => id == NoteEnv);
        Assert.Contains(envIds, id => id == TriggerEnv);
        Assert.Contains(spawns, p => EnvObjId(p) == SupplyChestEnv && EnvObjUniqueKey(p) == 313571859);
    }

    [Fact]
    public async Task V213_load_complete_sends_Kibelisk_1300671_on_1100()
    {
        Assert.Equal(1300671, Kibelisks.OnMap(1100)[0].EnvObj);
        var store = new FakeCharacterStore();
        var at = new Vector3d(14430, -1210, 7248);
        var load = await SelectIshalgenAndLoadAsync(store, at);
        var envSpawns = load.Where(p => GameSessionTestHelpers.Op(p) == 0x3634).Select(EnvObjId).Where(i => i.HasValue).Select(i => i!.Value).ToList();
        Assert.Contains(envSpawns, id => id == KibeliskEnv);
    }

    [Fact]
    public async Task V213_supply_chest_1300653_spawns_near_entry_at_9129_minus952()
    {
        var store = new FakeCharacterStore();
        var at = new Vector3d(9129, -952, 7083);
        var session = await SelectIshalgenAsync(store, at);
        await AssertNoEnvSpawnsDuringPreLoadTicksAsync(session, Now + 100);
        var load = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 1500);
        Assert.Contains(load, p => EnvObjId(p) == SupplyChestEnv);
        AssertIshalgenEntryEnvObjects(load);
    }

    [Fact]
    public async Task V213_ticks_before_load_complete_send_no_env_spawns()
    {
        var store = new FakeCharacterStore();
        var at = new Vector3d(9129, -952, 7083);
        var session = await SelectIshalgenAsync(store, at);
        await AssertNoEnvSpawnsDuringPreLoadTicksAsync(session, Now + 100);
        var load = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 1500);
        AssertIshalgenEntryEnvObjects(load);
    }

    [Fact]
    public async Task V213_map_reload_resends_env_objects_after_load_complete()
    {
        var store = new FakeCharacterStore();
        var at = new Vector3d(14430, -1210, 7248);
        var session = await SelectIshalgenAsync(store, at);
        _ = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 150);
        session.Teleport(1100, new Vector3d(9129, -952, 7083), Now + 500);
        await AssertNoEnvSpawnsDuringPreLoadTicksAsync(session, Now + 500);
        var reload = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 2000);
        Assert.Contains(reload, p => EnvObjId(p) == KibeliskEnv);
        Assert.Contains(reload, p => EnvObjId(p) == SupplyChestEnv);
    }

    [Fact]
    public async Task V213_map_reload_with_3622_still_resends_env_objects()
    {
        var store = new FakeCharacterStore();
        var at = new Vector3d(14430, -1210, 7248);
        var session = await SelectIshalgenAsync(store, at);
        _ = await session.HandleAsync(new PacketWriter().U16(0x6AF4).ToArray(), Now + 150);
        session.Teleport(1100, at, Now + 500);
        await AssertNoEnvSpawnsDuringPreLoadTicksAsync(session, Now + 500);
        var reload = await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 2000);
        Assert.Contains(reload, p => EnvObjId(p) == KibeliskEnv);
    }
}

[Collection(ProtocolWireCollection.Name)]
public sealed class V209EnvObjectEntryUnchangedTests : IDisposable
{
    readonly ClientProtocolSettings previous;
    readonly WireVersion previousWire;

    const long Now = 1_760_010_600_000;

    public V209EnvObjectEntryUnchangedTests()
    {
        previous = ClientProtocolRuntime.Current;
        previousWire = WireContext.Current;
        ClientProtocolRuntime.Initialize(ClientProtocolSettings.Parse("2.0.9"));
        WireContext.Current = WireVersion.V209;
    }

    public void Dispose()
    {
        ClientProtocolRuntime.Initialize(previous);
        WireContext.Current = previousWire;
    }

    [Fact]
    public async Task V209_load_complete_still_includes_0x3634_in_one_burst()
    {
        var store = new FakeCharacterStore();
        var session = await GameSessionTestHelpers.EnterFreshSharedWorldAsync(store, Now, race: 2, level: 1, trainingDummy: false);
        session.Teleport(1100, new Vector3d(14430, -1210, 7248), Now + 10);
        var load = await session.HandleAsync(new PacketWriter().U16(0x3622).I32(1).ToArray(), Now + 20);
        Assert.Contains(load, p => GameSessionTestHelpers.Op(p) == 0x3634);
    }
}