using System.Text;

namespace NexoConverter.App.Services;

/// <summary>
/// Builds a VietQR (NAPAS 247, EMVCo merchant-presented QR) payload for a bank-account transfer, fully offline.
/// </summary>
public static class VietQr
{
    public const string NapasGuid = "A000000727";
    public const string ServiceAccount = "QRIBFTTA"; // transfer to account number (QRIBFTTC = to card)

    public static string Build(string bankBin, string account, long amount, string? content)
    {
        var sb = new StringBuilder();
        sb.Append(Tlv("00", "01"));                         // payload format indicator
        sb.Append(Tlv("01", amount > 0 ? "12" : "11"));    // 12 = dynamic (amount set), 11 = static
        sb.Append(Tlv("38",
            Tlv("00", NapasGuid) +
            Tlv("01", Tlv("00", bankBin) + Tlv("01", account)) +
            Tlv("02", ServiceAccount)));
        sb.Append(Tlv("53", "704"));                        // VND
        if (amount > 0) sb.Append(Tlv("54", amount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        sb.Append(Tlv("58", "VN"));
        if (!string.IsNullOrEmpty(content)) sb.Append(Tlv("62", Tlv("08", content)));
        sb.Append("6304");
        sb.Append(Crc16(sb.ToString()).ToString("X4"));
        return sb.ToString();
    }

    private static string Tlv(string tag, string value)
    {
        if (value.Length > 99) throw new ArgumentException("EMV field too long: " + tag);
        return tag + value.Length.ToString("D2") + value;
    }

    /// <summary>CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF) over the ASCII/UTF-8 bytes.</summary>
    public static ushort Crc16(string s)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in Encoding.UTF8.GetBytes(s))
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }
        return crc;
    }

    /// <summary>True when the trailing 6304XXXX CRC matches the rest of the payload.</summary>
    public static bool CrcValid(string payload)
    {
        int i = payload.LastIndexOf("6304", StringComparison.Ordinal);
        if (i < 0 || i + 8 != payload.Length) return false;
        return Crc16(payload[..(i + 4)]).ToString("X4") == payload[(i + 4)..].ToUpperInvariant();
    }
}
