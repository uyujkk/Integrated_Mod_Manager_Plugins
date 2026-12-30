using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImmPlugins.EfmiToEff;

namespace EfmiToEff.Tests;

/// <summary>A converted Mod names no folder of this PC, and is otherwise the same to the byte.</summary>
public sealed class LocalPathsTests : IDisposable
{
    private const string Mark = ";EFF_MATERIAL_IMPORT_ZLIB=";
    private readonly string _mod = Directory.CreateTempSubdirectory("imm-plugin-test-").FullName;

    public void Dispose() => Directory.Delete(_mod, recursive: true);

    // As the converter writes it, with numbers that a JSON library would write in another way.
    private const string Note = """
        {"format":"EFF_MATERIAL_IMPORT/1","source":"assets/girl/material/m_body.mat","value":{"m_Name":"体 \u4f53","m_Floats":[{"first":"_Cut","second":0.30000001192092896},{"first":"_Far","second":1e+16},{"first":"_Odd","second":NaN},{"first":"a\\b \"C:\" / d","second":1.0}]},
        "bindings":[{"path":"packages/com.game/skin.shader","previewSource":"C:\\Users\\some one\\AppData\\Local\\IMM\\inputs\\chr_01.eff","resourceIdentity":"cab-81c1:-448"},{"path":"","previewSource":""}],
        "textures":{"_BaseMap":{"colorSpace":1,"importedFile":"C:\\Users\\some one\\IMM\\textures\\T_body_\u4f53.png"},"_Ramp":{"importedFile":"d:/Üser/体/ramp.png"},"_Net":{"importedFile":"\\\\server\\some one\\net.png"},"_Top":{"importedFile":"C:\\"}}}
        """;

    private static readonly string Cleaned = Note.Replace(@"C:\\Users\\some one\\AppData\\Local\\IMM\\inputs\\", "").Replace(@"C:\\Users\\some one\\IMM\\textures\\", "")
        .Replace("d:/Üser/体/", "").Replace(@"\\\\server\\some one\\", "").Replace(@"""C:\\""", @"""""");

    private static string Pack(string note)
    {
        using var stream = new MemoryStream();
        using (var packing = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true)) packing.Write(Encoding.UTF8.GetBytes(note));
        return Convert.ToBase64String(stream.ToArray());
    }

    private static string Unpack(string line)
    {
        using var packed = new ZLibStream(new MemoryStream(Convert.FromBase64String(line[Mark.Length..])), CompressionMode.Decompress);
        return new StreamReader(packed, new UTF8Encoding(false, true)).ReadToEnd();
    }

    private static byte[] Number(long value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Word(string text) => [.. Number(Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Resource(int kind, byte[] content)
    {
        byte[] description = [.. Word("EFF_AUTHOR_MATERIAL_EDITS/1"), .. Word("MaterialBody"), .. Word("materials/体.effres"), .. Word("assets/girl/material/m_body.mat"), .. Word("m_body"),
            .. Number(content.Length), .. Word(Convert.ToHexString(SHA256.HashData(content)))];
        return [.. "EFF_AUTHOR_FILE3"u8, 3, 0, 0, 0, (byte)kind, 0, 0, 0, .. Number(description.Length), .. Number(content.Length), .. SHA256.HashData(description), .. description, .. content];
    }

    private static string Material(string note) => "format=EFFMAT\nversion=1\nname=体\n" + note + "\nfloat._Cut=0.5\n";

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_mod, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void OnlyTheFoldersGoAndEveryLengthAndChecksumFits()
    {
        string material = Write("materials/体.effres", Resource(2, Encoding.UTF8.GetBytes(Material(Mark + Pack(Note)))));
        Assert.True(LocalPaths.Remove(_mod));

        byte[] made = File.ReadAllBytes(material);
        string[] lines = Encoding.UTF8.GetString(made)[..^1].Split('\n');
        string note = lines.Single(line => line.StartsWith(Mark, StringComparison.Ordinal));
        Assert.Equal(Cleaned, Unpack(note));
        Assert.DoesNotContain("some one", Cleaned, StringComparison.Ordinal);
        // The same as if the converter had written it so, with the note packed as it is now.
        Assert.Equal(Resource(2, Encoding.UTF8.GetBytes(Material(note))), made);

        Assert.True(LocalPaths.Remove(_mod));
        Assert.Equal(made, File.ReadAllBytes(material));
    }

    [Fact]
    public void ANoteThatIsNotPackedIsReadAsWell()
    {
        string material = Write("materials/a.effres", Resource(2, Encoding.UTF8.GetBytes(Material(";EFF_MATERIAL_IMPORT=" + Note.ReplaceLineEndings("")))));
        Assert.True(LocalPaths.Remove(_mod));
        Assert.Equal(Resource(2, Encoding.UTF8.GetBytes(Material(";EFF_MATERIAL_IMPORT=" + Cleaned.ReplaceLineEndings("")))), File.ReadAllBytes(material));
    }

    [Fact]
    public void WhatNamesNoFolderIsNotWrittenAgain()
    {
        byte[][] files = [Resource(2, Encoding.UTF8.GetBytes(Material(Mark + Pack(Cleaned)))), Resource(2, Encoding.UTF8.GetBytes(Material("; nothing noted"))), Resource(1, Encoding.UTF8.GetBytes("\"C:\\\\Mesh\\\\data\""))];
        string[] paths = [.. files.Select((file, at) => Write($"materials/{at}.effres", file))];
        foreach (string path in paths) File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.True(LocalPaths.Remove(_mod));
        foreach (string path in paths) File.SetAttributes(path, FileAttributes.Normal);
        Assert.Equal(files, paths.Select(File.ReadAllBytes));
    }

    [Fact]
    public void AFileOfAnotherMakeStaysAndIsReportedWhileTheOthersAreCleaned()
    {
        byte[] good = Resource(2, Encoding.UTF8.GetBytes(Material(Mark + Pack(Note)))), changed = [.. good], longer = [.. good, 0], newer = [.. good];
        changed[^1] ^= 1;
        newer[16] = 4;
        byte[][] others = [changed, longer, newer, good[..50], [], "format=EFFMAT\n"u8.ToArray(), Resource(2, Encoding.UTF8.GetBytes(Material(";EFF_MATERIAL_IMPORT_ZSTD=" + Pack(Note)))), Resource(2, Encoding.UTF8.GetBytes(Material(Mark + "AAAA"))), Resource(2, Encoding.UTF8.GetBytes(Material(Mark + "no base64")))];
        foreach (byte[] other in others)
        {
            string odd = Write("materials/a.effres", other), usual = Write("materials/b.effres", good);
            Assert.False(LocalPaths.Remove(_mod));
            Assert.Equal(other, File.ReadAllBytes(odd));
            Assert.NotEqual(good, File.ReadAllBytes(usual));
        }
    }

    [Fact]
    public void TheListOfTheConversionKeepsTheNameOfTheMod()
    {
        const string list = "{\n  \"source\": {\n    \"efmi_name\": \"Mod 体\",\n    \"efmi_path\": \"C:\\\\Users\\\\some one\\\\Mods\\\\Mod 体\"\n  },\n  \"exported_at\": \"2026-12-30 00:02:45\"\n}";
        string path = Write(".eff-studio-export.json", Encoding.UTF8.GetBytes(list));
        Assert.True(LocalPaths.Remove(_mod));
        Assert.Equal(list.Replace(@"C:\\Users\\some one\\Mods\\", ""), File.ReadAllText(path));
        Assert.Equal("Mod 体", JsonDocument.Parse(File.ReadAllBytes(path)).RootElement.GetProperty("source").GetProperty("efmi_path").GetString());
    }
}
