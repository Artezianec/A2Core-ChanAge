using System.Text;
using Aion.Core;

namespace Aion.Protocol.Native;

/// <summary>
/// Server-to-client wire layouts decoded from the official 2.0.13 client capture (Elyos tutorial + Dawn Legion hub).
/// See <c>docs/research/official-2.0.13-cutscenes.md</c> and <c>docs/research/official-2.0.13-npc-dialog.md</c>.
/// </summary>
public static class Official2013Packets
{
    public const byte KindCutscene = 9;
    public const byte KindTalk = 0x13;
    public const byte KindTalkVariant = 0x2b;
    public const byte KindTutorial = 0x2e;

    public static bool Active => ClientProtocolRuntime.Current.UsesOfficial2013Wire;

    /// <summary>0x8d15 compact EventFuncAction_NT: leading 00, kind, ascii name, flag 00, runtime eventId, eight zero bytes, trailer.</summary>
    public static byte[] EventFunc(byte kind, string name, uint eventId = 0, byte trailer = 0)
    {
        var ascii = Encoding.ASCII.GetBytes(name);
        if (ascii.Length > 255) throw new ArgumentException("EventFunc name exceeds 255 bytes", nameof(name));
        return PacketWriter.Opcode(0x8d15).U8(0).U8(kind).U8(ascii.Length).Raw(ascii).U8(0).U32(eventId).Zeros(8).U8(trailer).ToArray();
    }

    public static byte[] Cutscene(string name, uint eventId, bool waitForClient = true) =>
        EventFunc(KindCutscene, name, eventId, waitForClient ? (byte)1 : (byte)0);

    public static byte[] Talk(string name, bool variant = false) =>
        EventFunc(variant ? KindTalkVariant : KindTalk, name);

    public static byte[] Tutorial(string name) => EventFunc(KindTutorial, name);

    /// <summary>0xe335 CutsceneComplete_RS with u8 name length, ascii name, u32 eventId (2.0.13).</summary>
    public static byte[] CutsceneCompleteReply(string cutscene, uint eventId, int result = 0)
    {
        var ascii = Encoding.ASCII.GetBytes(cutscene);
        if (ascii.Length > 255) throw new ArgumentException("Cutscene name exceeds 255 bytes", nameof(cutscene));
        return PacketWriter.Opcode(0xe335).U16(result).U8(ascii.Length).Raw(ascii).U32(eventId).Zeros(8).ToArray();
    }

    /// <summary>0xe002 after cutscene complete: eventId, padding, player character object id (2.0.13; not GroupRequest i64).</summary>
    public static byte[] CutsceneEventProgressed(uint eventId, int charObjId) =>
        PacketWriter.Opcode(0xe002).U32(eventId).Zeros(4).I32(charObjId).ToArray();

    /// <summary>0xe004 cutscene closed / timeline end (2.0.13).</summary>
    public static byte[] CutsceneEventComplete(uint eventId) =>
        PacketWriter.Opcode(0xe004).U32(eventId).Zeros(4).ToArray();

    /// <summary>0x8c01 shop open notice after 0xe241 for merchants (limited-goods list empty on first open).</summary>
    public static byte[] NpcShopOpened(int npcKey, long nowMs) =>
        PacketWriter.Opcode(0x8c01).U16(0).Varint(npcKey).Varint(0).I64(nowMs).ToArray();

}