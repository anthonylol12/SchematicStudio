namespace SchematicStudio.Core.Nbt;

/// <summary>
/// Codificación "Modified UTF-8" de Java (DataInput/DataOutput), usada por las cadenas NBT:
/// el carácter nulo se codifica con dos bytes y los caracteres suplementarios como pares
/// suplentes de tres bytes cada uno.
/// </summary>
public static class ModifiedUtf8
{
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length];
        int n = 0;
        int i = 0;
        while (i < bytes.Length)
        {
            byte b = bytes[i];
            if (b < 0x80)
            {
                chars[n++] = (char)b;
                i++;
            }
            else if ((b & 0xE0) == 0xC0 && i + 1 < bytes.Length)
            {
                chars[n++] = (char)(((b & 0x1F) << 6) | (bytes[i + 1] & 0x3F));
                i += 2;
            }
            else if ((b & 0xF0) == 0xE0 && i + 2 < bytes.Length)
            {
                chars[n++] = (char)(((b & 0x0F) << 12) | ((bytes[i + 1] & 0x3F) << 6) | (bytes[i + 2] & 0x3F));
                i += 3;
            }
            else if ((b & 0xF8) == 0xF0 && i + 3 < bytes.Length)
            {
                // UTF-8 estándar de 4 bytes: no es válido en Modified UTF-8, pero lo toleramos.
                int cp = ((b & 0x07) << 18) | ((bytes[i + 1] & 0x3F) << 12) | ((bytes[i + 2] & 0x3F) << 6) | (bytes[i + 3] & 0x3F);
                var s = char.ConvertFromUtf32(cp);
                if (n + s.Length > chars.Length) Array.Resize(ref chars, chars.Length + 2);
                foreach (var c in s) chars[n++] = c;
                i += 4;
            }
            else
            {
                chars[n++] = '�';
                i++;
            }
        }
        return new string(chars, 0, n);
    }

    public static byte[] Encode(string value)
    {
        int length = 0;
        foreach (var c in value)
            length += c != 0 && c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
        if (length > ushort.MaxValue)
            throw new NbtFormatException($"La cadena NBT supera 65535 bytes ({length}).");

        var bytes = new byte[length];
        int i = 0;
        foreach (var c in value)
        {
            if (c != 0 && c < 0x80)
            {
                bytes[i++] = (byte)c;
            }
            else if (c < 0x800)
            {
                bytes[i++] = (byte)(0xC0 | (c >> 6));
                bytes[i++] = (byte)(0x80 | (c & 0x3F));
            }
            else
            {
                bytes[i++] = (byte)(0xE0 | (c >> 12));
                bytes[i++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                bytes[i++] = (byte)(0x80 | (c & 0x3F));
            }
        }
        return bytes;
    }
}
