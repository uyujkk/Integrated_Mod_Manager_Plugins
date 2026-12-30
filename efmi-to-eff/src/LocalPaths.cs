using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ImmPlugins.EfmiToEff;

/// <summary>
/// Takes the folders of this PC out of a converted Mod. The converter notes where it found the game's textures and the EFMI
/// Mod, mostly below the user's own folder, so whoever gets the Mod could read the user's Windows name in it. EFF passes over
/// these notes, and Endfield Studio needs no more than the name of a file: that is what stays of each path.
/// </summary>
internal static partial class LocalPaths
{
    private const string Manifest = ".eff-studio-export.json";
    // A resource starts with a mark, its version and kind, the lengths of its description and its content, and the SHA-256 of
    // the description. The description of a material ends with the length and the SHA-256 of the content, the latter as text.
    private const int Head = 72, VersionAt = 16, KindAt = 20, DescriptionAt = 24, ContentAt = 32, HashAt = 40, Tail = 80, Material = 2;

    /// <summary>False when a file is not built as expected and was left as it is, so that it may still name a folder.</summary>
    public static bool Remove(string mod)
    {
        string manifest = Path.Combine(mod, Manifest);
        if (File.Exists(manifest) && Encoding.Latin1.GetString(File.ReadAllBytes(manifest)) is var text && Shorten(text) is var shorter && shorter != text) File.WriteAllBytes(manifest, Encoding.Latin1.GetBytes(shorter));
        // Each of them, also after one that is not understood.
        return Directory.GetFiles(mod, "*.effres", SearchOption.AllDirectories).Count(file => !Clean(file)) == 0;
    }

    private static bool Clean(string path)
    {
        byte[] head = new byte[Head];
        using (FileStream stream = File.OpenRead(path))
            if (stream.ReadAtLeast(head, Head, throwOnEndOfStream: false) < Head) return false;
        if (!head.AsSpan().StartsWith("EFF_AUTHOR_FILE3"u8) || BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(VersionAt)) != 3) return false;
        // Meshes, by far the most and largest, have no notes.
        if (BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(KindAt)) != Material) return true;

        byte[] file = File.ReadAllBytes(path);
        long described = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(DescriptionAt));
        if (described < Tail || described > file.Length - Head || BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(ContentAt)) != file.Length - Head - described) return false;
        Span<byte> before = file.AsSpan(0, Head + (int)described), description = before[Head..];
        ReadOnlySpan<byte> content = file.AsSpan(before.Length);
        if (!before.Slice(HashAt, SHA256.HashSizeInBytes).SequenceEqual(SHA256.HashData(description)) || !description[^Tail..].SequenceEqual(TailFor(content))) return false;

        string text = Encoding.Latin1.GetString(content), shorter;
        try { shorter = Shorten(Note().Replace(text, note => note.Groups["how"].Value == "ZLIB" ? note.Groups["name"].Value + Repack(note.Groups["data"].Value) : throw new InvalidDataException())); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { return false; }
        if (shorter == text) return true;

        byte[] fresh = Encoding.Latin1.GetBytes(shorter);
        TailFor(fresh).CopyTo(description[^Tail..]);
        BinaryPrimitives.WriteInt64LittleEndian(before[ContentAt..], fresh.Length);
        SHA256.HashData(description).CopyTo(before[HashAt..]);
        File.WriteAllBytes(path, [.. before, .. fresh]);
        return true;
    }

    private static byte[] TailFor(ReadOnlySpan<byte> content)
    {
        byte[] tail = new byte[Tail];
        BinaryPrimitives.WriteInt64LittleEndian(tail, content.Length);
        BinaryPrimitives.WriteInt64LittleEndian(tail.AsSpan(8), SHA256.HashSizeInBytes * 2);
        Encoding.ASCII.GetBytes(Convert.ToHexString(SHA256.HashData(content))).CopyTo(tail, 16);
        return tail;
    }

    private static string Repack(string data)
    {
        using var unpacked = new MemoryStream();
        using (var packed = new ZLibStream(new MemoryStream(Convert.FromBase64String(data)), CompressionMode.Decompress)) packed.CopyTo(unpacked);
        string text = Encoding.Latin1.GetString(unpacked.ToArray()), shorter = Shorten(text);
        if (shorter == text) return data;
        using var stream = new MemoryStream();
        using (var packing = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true)) packing.Write(Encoding.Latin1.GetBytes(shorter));
        return Convert.ToBase64String(stream.ToArray());
    }

    // Works on JSON as it is written, one character for each byte, so that nothing but the paths changes.
    private static string Shorten(string json) => FullPath().Replace(json, "\"${name}\"");

    [GeneratedRegex("""(?<!\\)"(?:[A-Za-z]:|\\\\)(?:\\\\|/)(?:(?:[^"\\\r\n]|\\.)*(?:\\\\|/))?(?<name>(?:[^"\\/\r\n]|\\[^\\\r\n])*)" """, RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex FullPath();

    [GeneratedRegex(@"^(?<name>;EFF_MATERIAL_IMPORT_(?<how>[^=\r\n]*)=)(?<data>[^\r\n]*)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Note();
}
