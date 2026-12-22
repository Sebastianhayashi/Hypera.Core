using HarfBuzzSharp;
using SkiaSharp;

namespace Hypera.Rendering;

/// <summary>
/// The one copy in the process of the bytes of a font file. Every registry and measurer that holds the same
/// bytes shares it, and it is freed when the last of them releases it.
/// </summary>
internal sealed class SharedFontData
{
    private static readonly object s_sync = new();
    private static readonly Dictionary<int, List<SharedFontData>> s_byLength = [];

    private readonly Dictionary<int, (Blob Blob, Face Face)> _faces = [];
    private int _users;

    private SharedFontData(SKData data) => Data = data;

    /// <summary>For Skia typefaces, which keep their own native reference to it.</summary>
    public SKData Data { get; }

    /// <summary>The entry that holds exactly <paramref name="bytes"/>. Each call needs one <see cref="Release"/>.</summary>
    public static SharedFontData Acquire(ReadOnlySpan<byte> bytes)
    {
        lock (s_sync)
        {
            if (!s_byLength.TryGetValue(bytes.Length, out List<SharedFontData>? entries))
            {
                s_byLength[bytes.Length] = entries = [];
            }

            foreach (SharedFontData entry in entries)
            {
                if (bytes.SequenceEqual(entry.Data.Span))
                {
                    entry._users++;
                    return entry;
                }
            }

            SKData data = SKData.CreateCopy(bytes)
                ?? throw new InsufficientMemoryException($"No memory for a font of {bytes.Length} bytes.");
            var created = new SharedFontData(data) { _users = 1 };
            entries.Add(created);
            return created;
        }
    }

    /// <summary>How many holders the entry with these bytes has now.</summary>
    internal static int UsersOf(ReadOnlySpan<byte> bytes)
    {
        lock (s_sync)
        {
            if (s_byLength.TryGetValue(bytes.Length, out List<SharedFontData>? entries))
            {
                foreach (SharedFontData entry in entries)
                {
                    if (bytes.SequenceEqual(entry.Data.Span))
                    {
                        return entry._users;
                    }
                }
            }

            return 0;
        }
    }

    /// <summary>The immutable HarfBuzz face of one font in the file, valid until <see cref="Release"/>.</summary>
    public Face GetFace(int ttcIndex)
    {
        lock (s_sync)
        {
            if (!_faces.TryGetValue(ttcIndex, out (Blob Blob, Face Face) loaded))
            {
                int length = checked((int)Data.Size);
                Blob blob = Loaded(new Blob(Data.Data, length, MemoryMode.ReadOnly), length);
                var face = new Face(blob, ttcIndex);
                face.MakeImmutable();
                _faces[ttcIndex] = loaded = (blob, face);
            }

            return loaded.Face;
        }
    }

    /// <summary>
    /// HarfBuzz reports no error when it runs out of memory, it hands out an empty blob. Text measured with
    /// that one would wrap differently from the same text in another engine.
    /// </summary>
    internal static Blob Loaded(Blob blob, int length)
    {
        if (blob.Length == length)
        {
            return blob;
        }

        blob.Dispose();
        throw new InsufficientMemoryException($"No memory for a font of {length} bytes.");
    }

    public void Release()
    {
        lock (s_sync)
        {
            if (--_users > 0)
            {
                return;
            }

            foreach ((Blob blob, Face face) in _faces.Values)
            {
                face.Dispose();
                blob.Dispose();
            }

            int length = checked((int)Data.Size);
            s_byLength[length].Remove(this);
            if (s_byLength[length].Count == 0)
            {
                s_byLength.Remove(length);
            }

            Data.Dispose();
        }
    }
}
