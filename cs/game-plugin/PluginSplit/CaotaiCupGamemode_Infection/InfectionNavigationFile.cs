namespace CaotaiCup.Gamemodes.Infection;

// Read only the stock map's nav asset; no extraction, engine hook, or dependency on a Steam install manifest.
internal static class InfectionNavigationFile
{
    // Current stock meshes are under 1 MiB. Bound both sources before allocating.
    private const int MaxNavBytes = 16 * 1024 * 1024;

    internal static byte[]? Read(string engineGameDirectory, string map)
    {
        if (!InfectionStockMaps.IsKnown(map)) return null;
        // CSS Server.GameDirectory is the engine's game root, not the csgo content directory.
        var maps = Path.Combine(engineGameDirectory, "csgo", "maps");
        var loose = Path.Combine(maps, map + ".nav");
        byte[]? looseBytes = null;
        if (File.Exists(loose))
        {
            using var stream = File.OpenRead(loose);
            if (stream.Length is <= 0 or > MaxNavBytes)
                throw new InvalidDataException("Invalid loose navigation size.");
            looseBytes = new byte[(int)stream.Length];
            stream.ReadExactly(looseBytes);
        }
        var packed = Path.Combine(maps, map + ".vpk");
        if (!File.Exists(packed)) return looseBytes;
        using var package = File.OpenRead(packed);
        var packedBytes = ReadMapPackage(package, map);
        // An ambiguous override is not proof of the runtime revision.
        if (looseBytes is not null && packedBytes is not null && !looseBytes.AsSpan().SequenceEqual(packedBytes))
            return null;
        return packedBytes ?? looseBytes;
    }

    internal static byte[]? ReadMapPackage(Stream package, string map)
    {
        using var reader = new BinaryReader(package, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 0x55aa1234) throw new InvalidDataException("Invalid map VPK signature.");
        uint version = reader.ReadUInt32(), treeLength = reader.ReadUInt32();
        long inlineEnd;
        if (version == 2)
        {
            uint dataLength = reader.ReadUInt32();
            _ = reader.ReadUInt32(); _ = reader.ReadUInt32(); _ = reader.ReadUInt32();
            inlineEnd = package.Position + treeLength + dataLength;
        }
        else if (version == 1) inlineEnd = package.Length;
        else throw new InvalidDataException("Unsupported map VPK version.");
        long treeEnd = package.Position + treeLength;
        if (treeEnd > inlineEnd || inlineEnd > package.Length) throw new InvalidDataException("Invalid map VPK sections.");
        (byte[] Preload, long Offset, uint Length)? asset = null;
        for (var ext = Text(); ext.Length != 0; ext = Text())
        for (var folder = Text(); folder.Length != 0; folder = Text())
        for (var name = Text(); name.Length != 0; name = Text())
        {
            _ = reader.ReadUInt32(); // CRC; SHA-256 is the revision check.
            ushort preloadLength = reader.ReadUInt16(), archive = reader.ReadUInt16();
            uint offset = reader.ReadUInt32(), length = reader.ReadUInt32();
            if (reader.ReadUInt16() != 0xffff || package.Position + preloadLength > treeEnd)
                throw new InvalidDataException("Invalid map VPK entry.");
            if (ext != "nav" || (folder != "maps" && folder != " ") || name != map)
            {
                package.Position += preloadLength;
                continue;
            }
            if (asset is not null || (length > 0 && (archive != 0x7fff || treeEnd + offset + length > inlineEnd)))
                throw new InvalidDataException("Ambiguous or non-inline stock nav entry.");
            asset = (reader.ReadBytes(preloadLength), treeEnd + offset, length);
        }
        if (asset is not { } nav) return null;
        long byteCount = nav.Preload.Length + (long)nav.Length;
        if (byteCount is <= 0 or > MaxNavBytes) throw new InvalidDataException("Invalid packed navigation size.");
        var bytes = new byte[(int)byteCount];
        nav.Preload.CopyTo(bytes, 0);
        if (nav.Length > 0)
        {
            package.Position = nav.Offset;
            package.ReadExactly(bytes.AsSpan(nav.Preload.Length));
        }
        return bytes;

        string Text()
        {
            var text = new System.Text.StringBuilder();
            while (package.Position < treeEnd && text.Length < 4096)
            {
                byte ch = reader.ReadByte();
                if (ch == 0) return text.ToString();
                text.Append((char)ch); // Stock asset names are ASCII; other entries are only skipped.
            }
            throw new InvalidDataException("Invalid map VPK tree.");
        }
    }
}
