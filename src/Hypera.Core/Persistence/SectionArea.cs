using System.Text;

namespace Hypera.Persistence;

// The extension area of .hss and .hrp files, laid out like the one of HEB v5. All integers are little-endian.
//   u32 sectionCount
//   per section: 4 bytes tag (ASCII), u16 flags (bit 0 = required), u16 section version, u64 length, payload
// A reader refuses a required section whose tag or version it does not know and skips an optional one.
internal static class SectionArea
{
    private const int MaxSectionCount = 1024;
    private const ushort Required = 1;

    public static void WriteEmpty(BinaryWriter writer) => writer.Write(0u);

    /// <summary>Reads past the area. This version knows no section.</summary>
    /// <returns>The tag of a required section, or null when the file can be read.</returns>
    /// <exception cref="InvalidDataException">The area is damaged.</exception>
    public static string? Skip(BinaryReader reader)
    {
        try
        {
            uint count = reader.ReadUInt32();
            if (count > MaxSectionCount)
            {
                throw new InvalidDataException($"Too many extension sections ({count}).");
            }

            var buffer = new byte[4096];
            for (uint i = 0; i < count; i++)
            {
                string tag = Encoding.ASCII.GetString(reader.ReadBytes(4));
                ushort flags = reader.ReadUInt16();
                reader.ReadUInt16(); // Section version.
                ulong length = reader.ReadUInt64();
                if ((flags & Required) != 0)
                {
                    return tag;
                }

                // Read rather than seek: a replay may come from a stream that cannot seek.
                while (length > 0)
                {
                    int read = reader.Read(buffer, 0, (int)Math.Min(length, (ulong)buffer.Length));
                    if (read == 0)
                    {
                        throw new InvalidDataException($"Extension section '{tag}' is longer than the file.");
                    }

                    length -= (ulong)read;
                }
            }

            return null;
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Truncated extension area.", ex);
        }
    }
}
