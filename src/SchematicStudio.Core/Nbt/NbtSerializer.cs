using System.Buffers.Binary;
using System.IO.Compression;

namespace SchematicStudio.Core.Nbt;

/// <summary>Lectura y escritura de NBT binario (big-endian, Java Edition) con detección de compresión.</summary>
public static class NbtSerializer
{
    /// <summary>Profundidad máxima de anidamiento admitida (protege frente a archivos corruptos o maliciosos).</summary>
    public const int MaxDepth = 512;

    /// <summary>Tamaño máximo de un array individual en bytes (512 MiB).</summary>
    public const long MaxArrayBytes = 512L * 1024 * 1024;

    public static NbtDocument ReadFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Read(fs);
    }

    /// <summary>Lee un documento NBT detectando automáticamente GZip, ZLib o datos sin comprimir.</summary>
    public static NbtDocument Read(Stream input)
    {
        var buffered = input.CanSeek ? input : new BufferedStream(input, 1 << 16);
        long start = buffered.CanSeek ? buffered.Position : 0;
        int b0 = buffered.ReadByte();
        int b1 = buffered.ReadByte();
        if (b0 < 0 || b1 < 0) throw new NbtFormatException("El archivo está vacío o es demasiado corto.");

        NbtCompression compression;
        if (b0 == 0x1F && b1 == 0x8B) compression = NbtCompression.GZip;
        else if (b0 == 0x78 && (b1 == 0x01 || b1 == 0x5E || b1 == 0x9C || b1 == 0xDA)) compression = NbtCompression.ZLib;
        else if (b0 == (int)NbtTagType.Compound) compression = NbtCompression.None;
        else throw new NbtFormatException("No es un archivo NBT reconocible (cabecera desconocida).");

        if (!buffered.CanSeek) throw new NbtFormatException("Se requiere un flujo con posicionamiento.");
        buffered.Position = start;

        Stream payload = compression switch
        {
            NbtCompression.GZip => new GZipStream(buffered, CompressionMode.Decompress, leaveOpen: true),
            NbtCompression.ZLib => new ZLibStream(buffered, CompressionMode.Decompress, leaveOpen: true),
            _ => buffered,
        };

        // No se libera el BufferedStream: cerraría el flujo del llamante cuando no hay compresión.
        var bufferedPayload = new BufferedStream(payload, 1 << 16);
        var reader = new Reader(bufferedPayload);
        var type = (NbtTagType)reader.ReadByte();
        if (type != NbtTagType.Compound)
            throw new NbtFormatException($"La etiqueta raíz debe ser Compound, se encontró {type}.");
        var name = reader.ReadString();
        var root = (NbtCompound)reader.ReadPayload(NbtTagType.Compound, 0);
        if (compression != NbtCompression.None) payload.Dispose();
        return new NbtDocument(name, root, compression);
    }

    public static void WriteFile(string path, NbtDocument document)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        Write(fs, document);
    }

    public static void Write(Stream output, NbtDocument document)
    {
        Stream target = document.Compression switch
        {
            NbtCompression.GZip => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            NbtCompression.ZLib => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => output,
        };
        var buffered = new BufferedStream(target, 1 << 16);
        var writer = new Writer(buffered);
        writer.WriteByte((byte)NbtTagType.Compound);
        writer.WriteString(document.RootName);
        writer.WritePayload(document.Root, 0);
        buffered.Flush();
        if (target != output) target.Dispose(); // finaliza el bloque comprimido sin cerrar 'output'
        output.Flush();
    }

    private sealed class Reader(Stream stream)
    {
        private readonly byte[] _buf = new byte[8];

        public byte ReadByte()
        {
            int b = stream.ReadByte();
            if (b < 0) throw new NbtFormatException("Fin de archivo inesperado: el NBT está truncado.");
            return (byte)b;
        }

        private void ReadExact(Span<byte> span)
        {
            try { stream.ReadExactly(span); }
            catch (EndOfStreamException) { throw new NbtFormatException("Fin de archivo inesperado: el NBT está truncado."); }
        }

        public short ReadInt16() { ReadExact(_buf.AsSpan(0, 2)); return BinaryPrimitives.ReadInt16BigEndian(_buf); }
        public int ReadInt32() { ReadExact(_buf.AsSpan(0, 4)); return BinaryPrimitives.ReadInt32BigEndian(_buf); }
        public long ReadInt64() { ReadExact(_buf.AsSpan(0, 8)); return BinaryPrimitives.ReadInt64BigEndian(_buf); }

        public string ReadString()
        {
            ReadExact(_buf.AsSpan(0, 2));
            int length = BinaryPrimitives.ReadUInt16BigEndian(_buf);
            if (length == 0) return string.Empty;
            Span<byte> bytes = length <= 256 ? stackalloc byte[length] : new byte[length];
            ReadExact(bytes);
            return ModifiedUtf8.Decode(bytes);
        }

        private int ReadArrayLength(int elementSize)
        {
            int length = ReadInt32();
            if (length < 0) throw new NbtFormatException($"Longitud de array negativa ({length}).");
            if ((long)length * elementSize > MaxArrayBytes)
                throw new NbtFormatException($"Array NBT demasiado grande ({length} elementos).");
            return length;
        }

        public NbtTag ReadPayload(NbtTagType type, int depth)
        {
            if (depth > MaxDepth) throw new NbtFormatException("Anidamiento NBT demasiado profundo.");
            switch (type)
            {
                case NbtTagType.Byte: return new NbtByte((sbyte)ReadByte());
                case NbtTagType.Short: return new NbtShort(ReadInt16());
                case NbtTagType.Int: return new NbtInt(ReadInt32());
                case NbtTagType.Long: return new NbtLong(ReadInt64());
                case NbtTagType.Float: return new NbtFloat(BitConverter.Int32BitsToSingle(ReadInt32()));
                case NbtTagType.Double: return new NbtDouble(BitConverter.Int64BitsToDouble(ReadInt64()));
                case NbtTagType.String: return new NbtString(ReadString());
                case NbtTagType.ByteArray:
                {
                    var data = new byte[ReadArrayLength(1)];
                    ReadExact(data);
                    return new NbtByteArray(data);
                }
                case NbtTagType.IntArray:
                {
                    int len = ReadArrayLength(4);
                    var raw = new byte[len * 4];
                    ReadExact(raw);
                    var data = new int[len];
                    for (int i = 0; i < len; i++) data[i] = BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(i * 4));
                    return new NbtIntArray(data);
                }
                case NbtTagType.LongArray:
                {
                    int len = ReadArrayLength(8);
                    var raw = new byte[len * 8];
                    ReadExact(raw);
                    var data = new long[len];
                    for (int i = 0; i < len; i++) data[i] = BinaryPrimitives.ReadInt64BigEndian(raw.AsSpan(i * 8));
                    return new NbtLongArray(data);
                }
                case NbtTagType.List:
                {
                    var elementType = (NbtTagType)ReadByte();
                    int count = ReadInt32();
                    if (count < 0) throw new NbtFormatException($"Longitud de lista negativa ({count}).");
                    if (elementType > NbtTagType.LongArray) throw new NbtFormatException($"Tipo de lista desconocido ({(int)elementType}).");
                    if (elementType == NbtTagType.End && count > 0)
                        throw new NbtFormatException("Lista de tipo End con elementos.");
                    var list = new NbtList(elementType);
                    for (int i = 0; i < count; i++) list.Add(ReadPayload(elementType, depth + 1));
                    return list;
                }
                case NbtTagType.Compound:
                {
                    var compound = new NbtCompound();
                    while (true)
                    {
                        var childType = (NbtTagType)ReadByte();
                        if (childType == NbtTagType.End) break;
                        if (childType > NbtTagType.LongArray)
                            throw new NbtFormatException($"Tipo de etiqueta desconocido ({(int)childType}).");
                        var name = ReadString();
                        compound[name] = ReadPayload(childType, depth + 1);
                    }
                    return compound;
                }
                default:
                    throw new NbtFormatException($"Tipo de etiqueta no válido ({(int)type}).");
            }
        }
    }

    private sealed class Writer(Stream stream)
    {
        private readonly byte[] _buf = new byte[8];

        public void WriteByte(byte b) => stream.WriteByte(b);
        private void WriteInt16(short v) { BinaryPrimitives.WriteInt16BigEndian(_buf, v); stream.Write(_buf, 0, 2); }
        private void WriteInt32(int v) { BinaryPrimitives.WriteInt32BigEndian(_buf, v); stream.Write(_buf, 0, 4); }
        private void WriteInt64(long v) { BinaryPrimitives.WriteInt64BigEndian(_buf, v); stream.Write(_buf, 0, 8); }

        public void WriteString(string value)
        {
            var bytes = ModifiedUtf8.Encode(value);
            BinaryPrimitives.WriteUInt16BigEndian(_buf, (ushort)bytes.Length);
            stream.Write(_buf, 0, 2);
            stream.Write(bytes);
        }

        public void WritePayload(NbtTag tag, int depth)
        {
            if (depth > MaxDepth) throw new NbtFormatException("Anidamiento NBT demasiado profundo.");
            switch (tag)
            {
                case NbtByte b: WriteByte((byte)b.Value); break;
                case NbtShort s: WriteInt16(s.Value); break;
                case NbtInt i: WriteInt32(i.Value); break;
                case NbtLong l: WriteInt64(l.Value); break;
                case NbtFloat f: WriteInt32(BitConverter.SingleToInt32Bits(f.Value)); break;
                case NbtDouble d: WriteInt64(BitConverter.DoubleToInt64Bits(d.Value)); break;
                case NbtString str: WriteString(str.Value); break;
                case NbtByteArray ba: WriteInt32(ba.Value.Length); stream.Write(ba.Value); break;
                case NbtIntArray ia:
                    WriteInt32(ia.Value.Length);
                    foreach (var v in ia.Value) WriteInt32(v);
                    break;
                case NbtLongArray la:
                    WriteInt32(la.Value.Length);
                    foreach (var v in la.Value) WriteInt64(v);
                    break;
                case NbtList list:
                    WriteByte((byte)(list.Count == 0 ? NbtTagType.End : list.ElementType));
                    WriteInt32(list.Count);
                    foreach (var item in list) WritePayload(item, depth + 1);
                    break;
                case NbtCompound c:
                    foreach (var (name, child) in c)
                    {
                        WriteByte((byte)child.TagType);
                        WriteString(name);
                        WritePayload(child, depth + 1);
                    }
                    WriteByte((byte)NbtTagType.End);
                    break;
                default:
                    throw new NbtFormatException($"Etiqueta no serializable: {tag.GetType().Name}.");
            }
        }
    }
}
