using System.Buffers.Binary;
using System.Numerics;
using CaotaiCup.Gamemodes.Infection;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class InfectionNavigationPolygonsTests
{
    [Fact]
    public void File_ids_select_faces_and_keep_every_corner_in_wire_order()
    {
        var data = Build();
        var original = data.Bytes.ToArray();
        var areas = InfectionNavigationPolygons.Read(data.Bytes, 2);

        Assert.Equal(2, areas.Count);
        Assert.Equal(new Vector3[] { new(4, 0, 1), new(8, 1, 5), new(4, 4, 2) }, areas[1]);
        Assert.Equal(new Vector3[] { new(0, 0, 0), new(4, 0, 1), new(4, 4, 2), new(0, 4, 3) }, areas[2]);
        Assert.Equal(original, data.Bytes);
    }

    [Fact]
    public void Concavity_collinear_turns_and_vertical_triangles_are_not_discarded()
    {
        foreach (float position in new[] { 1f, 2f })
        {
            var data = Build();
            data.Point("corner", new(position, position, 2));
            var face = InfectionNavigationPolygons.Read(data.Bytes, 2)[2];
            Assert.Equal(4, face.Length);
            Assert.Equal(new Vector3(position, position, 2), face[2]);
        }

        var vertical = Build();
        vertical.Point("tip", new(4, 2, 12));
        Assert.Equal(new Vector3(4, 2, 12), InfectionNavigationPolygons.Read(vertical.Bytes, 2)[1][1]);
    }

    [Fact]
    public void Every_truncation_and_unconsumed_trailing_byte_is_rejected()
    {
        var bytes = Build().Bytes;
        for (int n = 0; n < bytes.Length; ++n)
            Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(bytes.AsSpan(0, n), 2));
        Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read([.. bytes, 0], 2));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(int.MaxValue)]
    public void Expected_count_is_checked_before_allocating(int expected)
        => Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(Build().Bytes, expected));

    [Theory]
    [InlineData("magic", 0)]
    [InlineData("version", 35)]
    [InlineData("subversion", 2)]
    [InlineData("analysis", 0)]
    [InlineData("metadataFormat", 0)]
    [InlineData("vertices", -1)]
    [InlineData("polygons", 3)]
    [InlineData("index", 5)]
    [InlineData("index", 0)]
    [InlineData("moving", 0)]
    [InlineData("areaCount", 1)]
    [InlineData("id", 0)]
    [InlineData("id", 2)]
    [InlineData("flags", 2)]
    [InlineData("face", 0)]
    [InlineData("face", 2)]
    [InlineData("links", -1)]
    [InlineData("neighbor", 3)]
    [InlineData("neighbor", 2)]
    [InlineData("edge", 3)]
    [InlineData("ladderRef", 2)]
    [InlineData("ladderCount", -1)]
    [InlineData("ladderTarget", 3)]
    [InlineData("generation", 14)]
    [InlineData("tail", 0)]
    [InlineData("customFormat", 0)]
    [InlineData("length", -1)]
    [InlineData("compressedSize", -1)]
    [InlineData("frame", 0)]
    public void Unexpected_layout_or_dangling_reference_fails_closed(string field, int value)
    {
        var data = Build();
        BinaryPrimitives.WriteInt32LittleEndian(data.At(field), value);
        Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(data.Bytes, 2));
    }

    [Theory]
    [InlineData("arity", 2)]
    [InlineData("arity", 5)]
    [InlineData("padding", 1)]
    [InlineData("hull", 1)]
    public void Unsupported_face_hull_or_padding_is_rejected(string field, int value)
    {
        var data = Build();
        data.At(field)[0] = (byte)value;
        Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(data.Bytes, 2));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.MaxValue)]
    [InlineData(9000f)]
    public void Non_finite_or_unbounded_vertices_are_invalid(float value)
    {
        var data = Build();
        data.Point("corner", new(4, 4, value));
        Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(data.Bytes, 2));
    }

    [Fact]
    public void Bow_ties_and_repeated_geometry_are_invalid_even_with_distinct_indices()
    {
        foreach (var corner in new[] { new Vector3(-1, 2, 2), new Vector3(0, 0, 0) })
        {
            var data = Build();
            data.Point("corner", corner);
            Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(data.Bytes, 2));
        }
    }

    [Fact]
    public void Duplicate_link_on_one_edge_is_rejected()
    {
        var data = Build();
        int offset = data.Offsets["neighbor"];
        var repeated = data.Bytes.AsSpan(offset, 8).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(data.At("links"), 2);
        byte[] bytes = [.. data.Bytes[..offset], .. repeated, .. data.Bytes[offset..]];
        Assert.Throws<InvalidDataException>(() => InfectionNavigationPolygons.Read(bytes, 2));
    }

    private sealed record Fixture(byte[] Bytes, Dictionary<string, int> Offsets)
    {
        internal Span<byte> At(string name) => Bytes.AsSpan(Offsets[name]);

        internal void Point(string name, Vector3 value)
        {
            var at = At(name);
            BinaryPrimitives.WriteSingleLittleEndian(at, value.X);
            BinaryPrimitives.WriteSingleLittleEndian(at[4..], value.Y);
            BinaryPrimitives.WriteSingleLittleEndian(at[8..], value.Z);
        }
    }

    // Invented two-face input. The areas deliberately use a different order than the table.
    private static Fixture Build()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var offsets = new Dictionary<string, int>();
        void Mark(string field) => offsets.Add(field, (int)stream.Position);
        void Word(string field, uint value) { Mark(field); writer.Write(value); }
        void Align() { while (stream.Position % 8 != 0) writer.Write((byte)0); }
        void Vertex(float x, float y, float z) { writer.Write(x); writer.Write(y); writer.Write(z); }
        void Metadata(int length)
        {
            var header = new byte[120];
            var payload = new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x4B563305);
            new Guid("7412167c-06e9-4698-aff2-e63eb59037e7").TryWriteBytes(header.AsSpan(4));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(48), length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(52), length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(72), length);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(length - 4), 0xFFEEDD00);
            writer.Write(header);
            writer.Write(payload);
        }

        Word("magic", 0xFEEDFACE);
        Word("version", 36);
        Word("subversion", 1);
        Word("analysis", 0x01000001);
        offsets.Add("metadataFormat", (int)stream.Position + 4);
        Metadata(9);
        Word("vertices", 5);
        Vertex(0, 0, 0);
        Vertex(4, 0, 1);
        Mark("corner");
        Vertex(4, 4, 2);
        Vertex(0, 4, 3);
        Mark("tip");
        Vertex(8, 1, 5);
        Word("polygons", 2);
        Mark("arity");
        writer.Write((byte)4);
        writer.Write(0);
        Word("index", 1);
        writer.Write(2);
        writer.Write(3);
        Word("moving", uint.MaxValue);
        writer.Write((byte)3);
        foreach (int index in new[] { 1, 4, 2 }) writer.Write(index);
        writer.Write(uint.MaxValue);
        writer.Write(0L);
        Mark("padding");
        Align();
        Metadata(9);

        Word("areaCount", 2);
        writer.Write(2);
        Word("flags", 0x10000);
        writer.Write(0);
        Mark("hull");
        writer.Write((byte)0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        Word("links", 1);
        Word("neighbor", 1);
        Word("edge", 2);
        writer.Write(0L);
        writer.Write(new byte[5]);
        writer.Write(1);
        Word("ladderRef", 1);
        writer.Write(0);
        Word("id", 1);
        writer.Write(0L);
        writer.Write((byte)0);
        Word("face", 1);
        writer.Write(0);
        writer.Write(0L);
        foreach (int field in new[] { 1, 2, 1 }) writer.Write(field);
        writer.Write(new byte[13]);

        Word("ladderCount", 1);
        writer.Write(1);
        writer.Write(8f);
        Vertex(1, 1, 16);
        Vertex(1, 1, 0);
        writer.Write(16f);
        writer.Write(0);
        Word("ladderTarget", 1);
        writer.Write(new byte[24]);
        writer.Write(0);
        Word("generation", 13);
        writer.Write(1);
        writer.Write(new byte[36]);
        writer.Write(4);
        writer.Write(new byte[6]);
        writer.Write(1);
        writer.Write((byte)1);
        writer.Write(new byte[43]);
        Align();
        Metadata(139);
        Align();

        Word("tail", 0x4B563305);
        Mark("customFormat");
        writer.Write(new Guid("7300f029-8e00-45f9-b9c3-32e1403c9620").ToByteArray());
        writer.Write(2);
        writer.Write(new byte[24]);
        writer.Write(2);
        Word("length", 20);
        writer.Write(new byte[16]);
        writer.Write(1);
        Word("compressedSize", 10);
        writer.Write(1);
        writer.Write(10);
        writer.Write(new byte[32]);
        Mark("frame");
        for (int i = 0; i < 2; i++)
        {
            writer.Write(0xFD2FB528);
            writer.Write(new byte[] { 0x20, 1, 9, 0, 0, 0 });
        }
        return new Fixture(stream.ToArray(), offsets);
    }
}
