using System.Buffers.Binary;
using System.Numerics;

namespace CaotaiCup.Gamemodes.Infection;

// Only the static, single-player-hull NAV 36.1 layout in the stock map catalog.
// The caller verifies the complete NAV digest before handing us the same bytes.
internal static class InfectionNavigationPolygons
{
    private const int MaxAreas = 16_384;
    private const int MaxBytes = 64 * 1024 * 1024;
    private const int MaxLadders = 256;
    private const int MaxLinksPerSide = 64;
    private static readonly Guid GenericFormat = new("7412167c-06e9-4698-aff2-e63eb59037e7");
    private static readonly Guid StockCustomFormat = new("7300f029-8e00-45f9-b9c3-32e1403c9620");

    internal static IReadOnlyDictionary<uint, Vector3[]> Read(ReadOnlySpan<byte> verifiedNav, int expectedCount)
    {
        Require(expectedCount is > 0 and <= MaxAreas && verifiedNav.Length <= MaxBytes, "Size limit");
        var input = new Reader(verifiedNav);
        Require(input.Word() == 0xFEEDFACE && input.Word() == 36 && input.Word() == 1 &&
                input.Word() == 0x01000001, "Unsupported NAV layout");
        input.Metadata(plainLength: 9);

        int vertexCount = input.Count(expectedCount * 4);
        Require(vertexCount >= 3, "No vertices");
        var vertices = new Vector3[vertexCount];
        for (int i = 0; i < vertices.Length; ++i)
            vertices[i] = input.Point();

        Require(input.Word() == expectedCount, "Polygon count mismatch");
        var faces = new Vector3[expectedCount][];
        var used = new bool[vertexCount];
        for (int i = 0; i < faces.Length; ++i)
        {
            int count = input.Byte();
            Require(count is 3 or 4, "Unsupported polygon");
            var corners = new Vector3[count];
            var min = new Vector3(float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity);
            for (int j = 0; j < count; ++j)
            {
                int index = input.Count(vertexCount - 1);
                used[index] = true;
                Require(!corners.AsSpan(0, j).Contains(vertices[index]), "Repeated corner");
                corners[j] = vertices[index];
                min = Vector3.Min(min, corners[j]);
                max = Vector3.Max(max, corners[j]);
            }
            Require(Vector3.DistanceSquared(min, max) <= 8192 * 8192, "Excessive area bounds");
            Require(input.Word() == uint.MaxValue, "Movable polygon");
            if (count == 4)
                Require(!Intersects(corners[0], corners[1], corners[2], corners[3]) &&
                        !Intersects(corners[1], corners[2], corners[3], corners[0]), "Self-intersecting polygon");
            faces[i] = corners;
        }
        Require(!used.Contains(false), "Unreferenced vertex");
        input.Zeros(8);
        input.Align();
        input.Metadata(plainLength: 9);

        Require(input.Word() == expectedCount, "Area count mismatch");
        var result = new Dictionary<uint, Vector3[]>(expectedCount);
        var referenced = new bool[expectedCount];
        var requiredSides = new int[expectedCount + 1];
        Span<ulong> sideLinks = stackalloc ulong[MaxLinksPerSide];
        int lastLadder = 0;
        for (int i = 0; i < expectedCount; ++i)
        {
            uint id = input.Word();
            Require(id > 0 && id <= expectedCount, "Invalid file area ID");
            // Only the crouch flag is present on these maps. Hull 0 is the player hull.
            Require((input.Word() & ~0x10000u) == 0 && input.Word() == 0 && input.Byte() == 0, "Unsupported hull or flags");
            int index = input.Count(expectedCount - 1);
            Require(!referenced[index] && result.TryAdd(id, faces[index]), "Duplicate face or area ID");
            referenced[index] = true;
            input.Zeros(4);
            for (int edge = 0; edge < faces[index].Length; ++edge)
            {
                int links = input.Count(MaxLinksPerSide);
                for (int j = 0; j < links; ++j)
                {
                    int other = input.Count(expectedCount);
                    int side = input.Count(3);
                    Require(other != 0 && other != id, "Invalid adjacent area");
                    ulong link = ((ulong)other << 32) | (uint)side;
                    Require(!sideLinks[..j].Contains(link), "Duplicate link");
                    sideLinks[j] = link;
                    requiredSides[other] = Math.Max(requiredSides[other], side + 1);
                }
            }
            input.Zeros(5);
            for (int direction = 0; direction < 2; ++direction)
            {
                int links = input.Count(MaxLadders);
                for (int j = 0; j < links; ++j)
                {
                    int ladder = input.Count(MaxLadders);
                    Require(ladder > 0, "Invalid ladder ID");
                    lastLadder = Math.Max(lastLadder, ladder);
                }
            }
        }
        foreach (var (id, corners) in result)
            Require(corners.Length >= requiredSides[id], "Invalid adjacent edge");

        ReadTail(ref input, expectedCount, lastLadder);
        return result;
    }

    private static void ReadTail(ref Reader input, int areaCount, int lastLadder)
    {
        int ladders = input.Count(MaxLadders);
        Require(ladders >= lastLadder, "Missing ladder");
        for (int i = 1; i <= ladders; ++i)
        {
            Require(input.Word() == i && input.Scalar() > 0, "Invalid ladder header");
            input.Point();
            input.Point();
            Require(input.Scalar() > 0 && input.Word() <= 3, "Invalid ladder geometry");
            for (int slot = 0; slot < 7; ++slot)
                Require(input.Word() <= areaCount, "Unknown ladder area");
        }

        // Generation settings v13, empty preset and file names, exactly one hull.
        var settings = input.Take(106);
        Require(Field(settings, 0) == 0 && Field(settings, 4) == 13 && Field(settings, 8) == 1 &&
                Field(settings, 48) == 4 && settings[56] == 0 && settings[57] == 0 &&
                Field(settings, 58) == 1 && settings[62] == 1 && settings[105] == 0, "Unsupported generation settings");
        input.Align();
        input.Metadata(plainLength: 139);
        input.Align();
        input.Metadata();
        Require(input.AtEnd, "Trailing data");
    }

    // A few stock triangles are vertical. Preserve their IDs and all XYZ values;
    // walkable projection is a separate decision. Concave and collinear turns are legal.
    private static bool Intersects(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        static double Turn(Vector3 p, Vector3 q, Vector3 r) =>
            ((double)q.X - p.X) * ((double)r.Y - p.Y) - ((double)q.Y - p.Y) * ((double)r.X - p.X);
        return Math.Max(a.X, b.X) >= Math.Min(c.X, d.X) && Math.Max(c.X, d.X) >= Math.Min(a.X, b.X) &&
               Math.Max(a.Y, b.Y) >= Math.Min(c.Y, d.Y) && Math.Max(c.Y, d.Y) >= Math.Min(a.Y, b.Y) &&
               Turn(a, b, c) * Turn(a, b, d) <= 0 && Turn(c, d, a) * Turn(c, d, b) <= 0;
    }

    private static uint Field(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private static void Require(bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException($"Invalid stock navigation: {reason}.");
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _offset;

        internal bool AtEnd => _offset == _data.Length;
        internal byte Byte() => Take(1)[0];
        internal uint Word() => Field(Take(4), 0);
        internal void Zeros(int count) => Require(Take(count).IndexOfAnyExcept((byte)0) < 0, "Reserved bytes");
        internal void Align() => Zeros((-_offset) & 7);

        internal ReadOnlySpan<byte> Take(int count)
        {
            Require((uint)count <= (uint)(_data.Length - _offset), "Truncated data");
            var value = _data.Slice(_offset, count);
            _offset += count;
            return value;
        }

        internal int Count(int limit)
        {
            uint count = Word();
            Require(count <= limit, "Index or count out of range");
            return (int)count;
        }

        internal float Scalar()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            Require(float.IsFinite(value) && MathF.Abs(value) <= 65_536, "Invalid coordinate");
            return value;
        }

        internal Vector3 Point() => new(Scalar(), Scalar(), Scalar());

        // KV3 v5 envelopes are length-delimited. Metadata is not a source of geometry.
        // Do not scan for magic bytes or expand the compressed custom data.
        internal void Metadata(int plainLength = 0)
        {
            var header = Take(120);
            var format = new Guid(header.Slice(4, 16));
            uint size = Field(header, 48), stored = Field(header, 52);
            Require(Field(header, 0) == 0x4B563305 && Field(header, 24) == 0 &&
                    Field(header, 56) == 0 && Field(header, 60) == 0 &&
                    size is > 0 and <= MaxBytes && stored is > 0 and <= MaxBytes &&
                    (ulong)Field(header, 72) + Field(header, 80) == size, "Invalid KV3 header");
            var content = Take((int)stored);
            if (plainLength != 0)
            {
                Require(format == GenericFormat && Field(header, 20) == 0 && size == plainLength && stored == size &&
                        Field(header, 76) == 0 && Field(header, 84) == 0 &&
                        Field(content, content.Length - 4) == 0xFFEEDD00, "Invalid plain metadata");
                return;
            }

            uint first = Field(header, 76), second = Field(header, 84);
            Require(format == StockCustomFormat && Field(header, 20) == 2 && first >= 9 && second >= 9 &&
                    (ulong)first + second == stored && Field(content, 0) == 0xFD2FB528 &&
                    Field(content, (int)first) == 0xFD2FB528, "Invalid compressed metadata");
        }
    }
}
