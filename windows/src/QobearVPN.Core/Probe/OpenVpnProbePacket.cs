namespace QobearVPN.Core.Probe;

/// <summary>
/// OpenVPN v2 control-channel packet framing for TLS handshake latency probes.
/// </summary>
public static class OpenVpnProbePacket
{
    public static byte[] Request(byte[] session)
    {
        if (session.Length != 8) throw new ArgumentException("Session must be 8 bytes", nameof(session));
        var pkt = new byte[14];
        pkt[0] = 0x38;
        Buffer.BlockCopy(session, 0, pkt, 1, 8);
        return pkt;
    }

    public static byte[] ServerSession(byte[] reply) => reply[1..9];

    public static long PacketId(byte[] reply)
    {
        int count = reply[9] & 0xFF;
        int at = 10 + count * 4 + 8;
        long acc = 0;
        for (int i = 0; i < 4; i++)
            acc = (acc << 8) | (uint)(reply[at + i] & 0xFF);
        return acc;
    }

    public static byte[] Control(
        byte[] session,
        long ackId,
        byte[] remoteSession,
        long packetId,
        byte[] payload)
    {
        var pkt = new byte[1 + 8 + 1 + 4 + 8 + 4 + payload.Length];
        int pos = 0;
        pkt[pos++] = 0x20;
        Buffer.BlockCopy(session, 0, pkt, pos, 8);
        pos += 8;
        pkt[pos++] = 1;
        WriteU32(pkt, pos, ackId);
        pos += 4;
        Buffer.BlockCopy(remoteSession, 0, pkt, pos, 8);
        pos += 8;
        WriteU32(pkt, pos, packetId);
        pos += 4;
        Buffer.BlockCopy(payload, 0, pkt, pos, payload.Length);
        return pkt;
    }

    public static int Opcode(byte[] packet) => packet.Length == 0 ? -1 : (packet[0] & 0xFF) >> 3;

    public static byte[]? ControlPayload(byte[] packet)
    {
        if (Opcode(packet) != 4 || packet.Length < 14) return null;
        int count = packet[9] & 0xFF;
        int at = 10 + count * 4 + (count > 0 ? 8 : 0) + 4;
        return at <= packet.Length ? packet[at..] : null;
    }

    public static bool Accepts(byte[] packet, byte[] session)
    {
        if (session.Length != 8 || packet.Length < 26 || (packet[0] & 0xFF) != 0x40) return false;
        int count = packet[9] & 0xFF;
        if (count is < 1 or > 32 || packet.Length < 10 + count * 4 + 12) return false;
        int offset = 10 + count * 4;
        if (!packet.AsSpan(offset, 8).SequenceEqual(session)) return false;

        for (int i = 0; i < count; i++)
        {
            int start = 10 + i * 4;
            if (packet[start] == 0 && packet[start + 1] == 0 && packet[start + 2] == 0 && packet[start + 3] == 0)
                return true;
        }
        return false;
    }

    private static void WriteU32(byte[] dst, int offset, long v)
    {
        dst[offset] = (byte)(v >> 24);
        dst[offset + 1] = (byte)(v >> 16);
        dst[offset + 2] = (byte)(v >> 8);
        dst[offset + 3] = (byte)v;
    }
}
