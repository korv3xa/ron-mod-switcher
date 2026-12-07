using System.Text;

namespace RoNModSwitcher.Core.Services;

public enum PakReadStatus
{
    Parsed = 0,
    Encrypted = 1,
    Unsupported = 2,
    Corrupt = 3
}

public sealed record PakReadResult(PakReadStatus Status, IReadOnlyList<string> NormalizedPaths);

public static class PakIndexReader
{
    private const uint PakMagic = 0x5A6F12E1;
    private static readonly byte[] UtocMagic = Encoding.ASCII.GetBytes("-==--==--==--==-");

    public static PakReadResult ReadIndex(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        try
        {
            var ext = Path.GetExtension(filePath);
            if (ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase))
            {
                return ReadUtocIndex(filePath);
            }

            if (ext.Equals(".pak", StringComparison.OrdinalIgnoreCase))
            {
                return ReadPakIndex(filePath);
            }

            return new PakReadResult(PakReadStatus.Unsupported, Array.Empty<string>());
        }
        catch
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }
    }

    public static string NormalizeAssetPath(string? mountPoint, string? relativePath)
    {
        var mp = (mountPoint ?? string.Empty).Replace('\\', '/').Trim();
        var rel = (relativePath ?? string.Empty).Replace('\\', '/').Trim();

        while (mp.StartsWith("../", StringComparison.Ordinal))
        {
            mp = mp[3..];
        }
        mp = mp.Trim('/');

        while (rel.StartsWith("../", StringComparison.Ordinal))
        {
            rel = rel[3..];
        }
        rel = rel.Trim('/');

        string combined;
        if (string.IsNullOrEmpty(mp))
        {
            combined = rel;
        }
        else if (string.IsNullOrEmpty(rel))
        {
            combined = mp;
        }
        else if (rel.StartsWith(mp + "/", StringComparison.OrdinalIgnoreCase))
        {
            combined = rel;
        }
        else
        {
            combined = $"{mp}/{rel}";
        }

        return combined.ToLowerInvariant();
    }

    private static PakReadResult ReadPakIndex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long fileLen = fs.Length;
        if (fileLen < 45)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        int tailLen = (int)Math.Min(300, fileLen);
        fs.Seek(fileLen - tailLen, SeekOrigin.Begin);
        var tail = new byte[tailLen];
        int read = ReadExact(fs, tail, tailLen);
        if (read < tailLen)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        // Scan backwards for FPakInfo magic 0x5A6F12E1 (little-endian: E1 12 6F 5A)
        bool foundFooter = false;
        bool encryptedIndex = false;
        int version = 0;
        long indexOffset = 0;
        long indexSize = 0;

        for (int i = tailLen - 44; i >= 1; i--)
        {
            if (tail[i] != 0xE1 || tail[i + 1] != 0x12 || tail[i + 2] != 0x6F || tail[i + 3] != 0x5A)
            {
                continue;
            }

            int candVersion = BitConverter.ToInt32(tail, i + 4);
            long candOffset = BitConverter.ToInt64(tail, i + 8);
            long candSize = BitConverter.ToInt64(tail, i + 16);

            if (candVersion is >= 4 and <= 11 &&
                candOffset >= 0 &&
                candSize > 0 &&
                candOffset + candSize <= fileLen)
            {
                encryptedIndex = tail[i - 1] != 0;
                version = candVersion;
                indexOffset = candOffset;
                indexSize = candSize;
                foundFooter = true;
                break;
            }
        }

        if (!foundFooter)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        if (encryptedIndex)
        {
            return new PakReadResult(PakReadStatus.Encrypted, Array.Empty<string>());
        }

        if (indexSize > 64 * 1024 * 1024)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        fs.Seek(indexOffset, SeekOrigin.Begin);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        if (!TryReadFString(br, out var mountPoint))
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        int numEntries = br.ReadInt32();
        if (numEntries < 0 || numEntries > 500_000)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        if (version >= 10)
        {
            // PathHashIndex format (v10 / v11)
            _ = br.ReadUInt64(); // PathHashSeed
            int hasPathHashIndex = br.ReadInt32();
            if (hasPathHashIndex != 0)
            {
                _ = br.ReadInt64(); // offset
                _ = br.ReadInt64(); // size
                _ = br.ReadBytes(20); // hash
            }

            int hasFullDirectoryIndex = br.ReadInt32();
            if (hasFullDirectoryIndex == 0)
            {
                return new PakReadResult(
                    numEntries == 0 ? PakReadStatus.Parsed : PakReadStatus.Unsupported,
                    Array.Empty<string>());
            }

            long fullDirOffset = br.ReadInt64();
            long fullDirSize = br.ReadInt64();
            _ = br.ReadBytes(20); // hash

            if (fullDirOffset < 0 || fullDirSize <= 0 || fullDirOffset + fullDirSize > fileLen || fullDirSize > 64 * 1024 * 1024)
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }

            fs.Seek(fullDirOffset, SeekOrigin.Begin);
            using var dirBr = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
            int dirCount = dirBr.ReadInt32();
            if (dirCount < 0 || dirCount > 500_000)
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int d = 0; d < dirCount; d++)
            {
                if (!TryReadFString(dirBr, out var dirName))
                {
                    return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
                }

                int fileCount = dirBr.ReadInt32();
                if (fileCount < 0 || fileCount > 500_000)
                {
                    return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
                }

                for (int f = 0; f < fileCount; f++)
                {
                    if (!TryReadFString(dirBr, out var fileName))
                    {
                        return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
                    }

                    _ = dirBr.ReadInt32(); // EncodedEntryOffset
                    var rel = CombineRelative(dirName, fileName);
                    var normalized = NormalizeAssetPath(mountPoint, rel);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        paths.Add(normalized);
                    }
                }
            }

            return new PakReadResult(PakReadStatus.Parsed, paths.ToList());
        }
        else
        {
            // Legacy v4–v9 index format: Filename + FPakEntry interleaved
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < numEntries; i++)
            {
                if (!TryReadFString(br, out var fileName))
                {
                    return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
                }

                // Skip FPakEntry: Offset(8) + Size(8) + UncompressedSize(8) + CompressionMethod(4) + Hash(20)
                _ = br.ReadInt64();
                _ = br.ReadInt64();
                _ = br.ReadInt64();
                int compressionMethod = br.ReadInt32();
                _ = br.ReadBytes(20);

                if (compressionMethod != 0)
                {
                    int blockCount = br.ReadInt32();
                    if (blockCount < 0 || blockCount > 100_000)
                    {
                        return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
                    }
                    fs.Seek(blockCount * 16L, SeekOrigin.Current);
                }

                _ = br.ReadByte(); // Flags
                _ = br.ReadUInt32(); // CompressionBlockSize

                var normalized = NormalizeAssetPath(mountPoint, fileName);
                if (!string.IsNullOrEmpty(normalized))
                {
                    paths.Add(normalized);
                }
            }

            return new PakReadResult(PakReadStatus.Parsed, paths.ToList());
        }
    }

    private static PakReadResult ReadUtocIndex(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        long fileLen = fs.Length;
        if (fileLen < 144)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        var header = new byte[144];
        if (ReadExact(fs, header, 144) < 144)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        for (int i = 0; i < UtocMagic.Length; i++)
        {
            if (header[i] != UtocMagic[i])
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }
        }

        byte version = header[16];
        uint tocHeaderSize = BitConverter.ToUInt32(header, 20);
        uint tocEntryCount = BitConverter.ToUInt32(header, 24);
        uint compressedBlockCount = BitConverter.ToUInt32(header, 28);
        uint compressedBlockEntrySize = BitConverter.ToUInt32(header, 32);
        uint compressionMethodCount = BitConverter.ToUInt32(header, 36);
        uint compressionMethodNameLen = BitConverter.ToUInt32(header, 40);
        uint directoryIndexSize = BitConverter.ToUInt32(header, 48);
        byte containerFlags = header[88];
        uint perfectHashSeedsCount = BitConverter.ToUInt32(header, 92);
        uint chunksWithoutPerfectHashCount = BitConverter.ToUInt32(header, 104);

        const byte flagEncrypted = 0x04;
        const byte flagSigned = 0x08;

        if ((containerFlags & flagEncrypted) != 0)
        {
            return new PakReadResult(PakReadStatus.Encrypted, Array.Empty<string>());
        }

        if (version < 2 || tocHeaderSize < 144)
        {
            return new PakReadResult(PakReadStatus.Unsupported, Array.Empty<string>());
        }

        if (directoryIndexSize == 0)
        {
            return new PakReadResult(
                tocEntryCount == 0 ? PakReadStatus.Parsed : PakReadStatus.Unsupported,
                Array.Empty<string>());
        }

        if (directoryIndexSize > 64 * 1024 * 1024)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        long offset = tocHeaderSize;
        offset += tocEntryCount * 12L; // FIoChunkId
        offset += tocEntryCount * 10L; // FIoOffsetAndLength
        if (version >= 4)
        {
            offset += perfectHashSeedsCount * 4L;
        }
        if (version >= 5)
        {
            offset += chunksWithoutPerfectHashCount * 4L;
        }
        offset += compressedBlockCount * (long)compressedBlockEntrySize;
        offset += compressionMethodCount * (long)compressionMethodNameLen;

        if ((containerFlags & flagSigned) != 0)
        {
            if (offset + 4 > fileLen)
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }
            fs.Seek(offset, SeekOrigin.Begin);
            var hashSizeBuf = new byte[4];
            if (ReadExact(fs, hashSizeBuf, 4) < 4)
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }
            uint hashSize = BitConverter.ToUInt32(hashSizeBuf, 0);
            offset += 4L + hashSize + hashSize + compressedBlockCount * 20L;
        }

        if (offset < 0 || offset + directoryIndexSize > fileLen)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        fs.Seek(offset, SeekOrigin.Begin);
        var dirBuf = new byte[directoryIndexSize];
        if (ReadExact(fs, dirBuf, (int)directoryIndexSize) < (int)directoryIndexSize)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        using var ms = new MemoryStream(dirBuf, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

        if (!TryReadFString(br, out var mountPoint))
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        int dirCount = br.ReadInt32();
        if (dirCount < 0 || dirCount > 500_000 || ms.Position + dirCount * 20L > ms.Length)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        var dirs = new (uint Name, uint Parent, uint FirstChild, uint NextSibling, uint FirstFile)[dirCount];
        for (int i = 0; i < dirCount; i++)
        {
            dirs[i] = (br.ReadUInt32(), br.ReadUInt32(), br.ReadUInt32(), br.ReadUInt32(), br.ReadUInt32());
        }

        int fileCount = br.ReadInt32();
        if (fileCount < 0 || fileCount > 500_000 || ms.Position + fileCount * 12L > ms.Length)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        var files = new (uint Name, uint NextFile, uint UserData)[fileCount];
        for (int i = 0; i < fileCount; i++)
        {
            files[i] = (br.ReadUInt32(), br.ReadUInt32(), br.ReadUInt32());
        }

        int stringCount = br.ReadInt32();
        if (stringCount < 0 || stringCount > 1_000_000)
        {
            return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
        }

        var strings = new string[stringCount];
        for (int i = 0; i < stringCount; i++)
        {
            if (!TryReadFString(br, out var s))
            {
                return new PakReadResult(PakReadStatus.Corrupt, Array.Empty<string>());
            }
            strings[i] = s;
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirPathCache = new string[dirCount];

        string GetDirPath(int idx)
        {
            if (idx < 0 || idx >= dirCount) return string.Empty;
            if (dirPathCache[idx] is not null) return dirPathCache[idx];

            var segments = new Stack<string>();
            int cur = idx;
            int guard = 0;
            while (cur >= 0 && cur < dirCount && guard++ < 256)
            {
                var d = dirs[cur];
                if (d.Name != uint.MaxValue && d.Name < (uint)stringCount)
                {
                    var seg = strings[d.Name].Trim('/');
                    if (!string.IsNullOrEmpty(seg))
                    {
                        segments.Push(seg);
                    }
                }
                cur = d.Parent == uint.MaxValue ? -1 : (int)d.Parent;
            }

            var built = string.Join('/', segments);
            dirPathCache[idx] = built;
            return built;
        }

        for (int d = 0; d < dirCount; d++)
        {
            uint fIdx = dirs[d].FirstFile;
            int guard = 0;
            string dirRel = GetDirPath(d);

            while (fIdx != uint.MaxValue && fIdx < (uint)fileCount && guard++ < 500_000)
            {
                var file = files[fIdx];
                if (file.Name != uint.MaxValue && file.Name < (uint)stringCount)
                {
                    var fileName = strings[file.Name];
                    var rel = CombineRelative(dirRel, fileName);
                    var normalized = NormalizeAssetPath(mountPoint, rel);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        paths.Add(normalized);
                    }
                }
                fIdx = file.NextFile;
            }
        }

        return new PakReadResult(PakReadStatus.Parsed, paths.ToList());
    }

    private static string CombineRelative(string dir, string file)
    {
        var d = dir.Replace('\\', '/').Trim('/');
        var f = file.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(d)) return f;
        if (string.IsNullOrEmpty(f)) return d;
        return $"{d}/{f}";
    }

    private static bool TryReadFString(BinaryReader br, out string value)
    {
        value = string.Empty;
        if (br.BaseStream.Position + 4 > br.BaseStream.Length)
        {
            return false;
        }

        int len = br.ReadInt32();
        if (len == 0)
        {
            return true;
        }

        if (len > 0)
        {
            if (len > 16384 || br.BaseStream.Position + len > br.BaseStream.Length)
            {
                return false;
            }
            var bytes = br.ReadBytes(len);
            value = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
            return true;
        }
        else
        {
            int charCount = -len;
            int byteCount = charCount * 2;
            if (charCount > 16384 || br.BaseStream.Position + byteCount > br.BaseStream.Length)
            {
                return false;
            }
            var bytes = br.ReadBytes(byteCount);
            value = Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            return true;
        }
    }

    private static int ReadExact(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}
