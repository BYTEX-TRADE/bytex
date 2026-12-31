using System.Reflection.PortableExecutable;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Bytex.Core.Plugins;

/// <summary>
/// A native dependency can have a .dll suffix even on Unix. Inspect the file
/// without running its initialization code. An unknown image must still fail
/// the managed assembly probe that led to this check.
/// </summary>
internal static class NativeDependency
{
    internal static bool IsLibrary(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        if (file.Length < header.Length) { return false; }
        file.ReadExactly(header);

        if (header.StartsWith("MZ"u8))
        {
            file.Position = 0;
            using var pe = new PEReader(file);
            PEHeaders headers = pe.PEHeaders;
            const Characteristics dll = Characteristics.Dll | Characteristics.ExecutableImage;
            return (headers.CoffHeader.Characteristics & dll) == dll &&
                headers.PEHeader?.CorHeaderTableDirectory is { RelativeVirtualAddress: 0, Size: 0 } &&
                headers.SectionHeaders.Any(s => s.SizeOfRawData > 0) &&
                headers.SectionHeaders.All(s => s.PointerToRawData >= 0 && s.SizeOfRawData >= 0 &&
                    (long)s.PointerToRawData + s.SizeOfRawData <= file.Length);
        }

        if (header.StartsWith("\u007fELF"u8)) { return IsElfLibrary(file, header); }
        return ReadUInt32LittleEndian(header) == 0xfeedfacf && IsMachLibrary(file, header);
    }

    private static bool Fits(ulong offset, ulong size, ulong length) => offset <= length && size <= length - offset;

    private static bool IsElfLibrary(Stream file, ReadOnlySpan<byte> header)
    {
        // ELF32/ELF64, little endian, current version, ET_DYN.
        if (header[4] is not (1 or 2) || header[5] != 1 || header[6] != 1 ||
            ReadUInt16LittleEndian(header[16..]) != 3 || ReadUInt32LittleEndian(header[20..]) != 1)
        {
            return false;
        }

        bool wide = header[4] == 2;
        int sizes = wide ? 52 : 40;
        ulong table = wide ? ReadUInt64LittleEndian(header[32..]) : ReadUInt32LittleEndian(header[28..]);
        int entrySize = ReadUInt16LittleEndian(header[(sizes + 2)..]);
        int count = ReadUInt16LittleEndian(header[(sizes + 4)..]);
        ulong length = (ulong)file.Length;
        if (entrySize != (wide ? 56 : 32) || !Fits(table, (ulong)(entrySize * count), length)) { return false; }

        file.Position = (long)table;
        Span<byte> entry = stackalloc byte[entrySize];
        bool load = false, dynamicTable = false;
        for (int i = 0; i < count; i++)
        {
            file.ReadExactly(entry);
            ulong offset = wide ? ReadUInt64LittleEndian(entry[8..]) : ReadUInt32LittleEndian(entry[4..]);
            ulong size = wide ? ReadUInt64LittleEndian(entry[32..]) : ReadUInt32LittleEndian(entry[16..]);
            if (size == 0) { continue; }
            if (!Fits(offset, size, length)) { return false; }
            switch (ReadUInt32LittleEndian(entry))
            {
                case 1: load = true; break; // PT_LOAD
                case 2: dynamicTable = true; break; // PT_DYNAMIC
            }
        }

        return load && dynamicTable;
    }

    private static bool IsMachLibrary(Stream file, ReadOnlySpan<byte> header)
    {
        // 64-bit Mach-O shared library with a bounded load-command table.
        if (ReadUInt32LittleEndian(header[12..]) != 6) { return false; } // MH_DYLIB
        uint count = ReadUInt32LittleEndian(header[16..]);
        long end = 32L + ReadUInt32LittleEndian(header[20..]);
        if (end > file.Length) { return false; }

        file.Position = 32;
        Span<byte> command = stackalloc byte[72];
        bool segment = false, identity = false;
        for (uint i = 0; i < count; i++)
        {
            if (end - file.Position < 8) { return false; }
            file.ReadExactly(command[..8]);
            uint size = ReadUInt32LittleEndian(command[4..]);
            long next = file.Position - 8 + size;
            if (size < 8 || next > end) { return false; }
            switch (ReadUInt32LittleEndian(command))
            {
                case 0x0d: // LC_ID_DYLIB
                    if (size < 24) { return false; }
                    identity = true;
                    break;
                case 0x19: // LC_SEGMENT_64
                    if (size < command.Length) { return false; }
                    file.ReadExactly(command[8..]);
                    ulong offset = ReadUInt64LittleEndian(command[40..]);
                    ulong bytes = ReadUInt64LittleEndian(command[48..]);
                    if (!Fits(offset, bytes, (ulong)file.Length)) { return false; }
                    segment |= bytes > 0;
                    break;
            }
            file.Position = next;
        }

        return segment && identity && file.Position == end;
    }
}
