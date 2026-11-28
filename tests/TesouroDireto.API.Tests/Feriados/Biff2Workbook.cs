using System.Text;

namespace TesouroDireto.API.Tests.Feriados;

internal sealed record Biff2Cell(string? TextValue, double? NumberValue)
{
    public static Biff2Cell Text(string value) => new(value, null);

    public static Biff2Cell Number(double value) => new(null, value);
}

internal static class Biff2Workbook
{
    public static byte[] WithDateRow(IReadOnlyList<Biff2Cell> cells)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteRecord(writer, 0x0009, [0x02, 0x00, 0x10, 0x00]);
        WriteRecord(writer, 0x001E, [8, .. Encoding.ASCII.GetBytes("m/d/yyyy")]);
        WriteRecord(writer, 0x0043, [0x00, 0x00, 0x00, 0x00]);
        WriteText(writer, 0, 0, "Data");
        WriteNumber(writer, 1, 0, new DateTime(2024, 12, 25).ToOADate());

        for (var index = 0; index < cells.Count; index++)
        {
            var column = (ushort)(index + 1);
            if (cells[index].TextValue is { } text)
            {
                WriteText(writer, 1, column, text);
            }
            else
            {
                WriteNumber(writer, 1, column, cells[index].NumberValue!.Value);
            }
        }

        WriteRecord(writer, 0x000A, []);

        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteText(BinaryWriter writer, ushort row, ushort column, string value)
    {
        var text = Encoding.ASCII.GetBytes(value);
        WriteRecord(writer, 0x0004,
        [
            .. BitConverter.GetBytes(row), .. BitConverter.GetBytes(column),
            0, 0, 0, (byte)text.Length, .. text
        ]);
    }

    private static void WriteNumber(BinaryWriter writer, ushort row, ushort column, double value) =>
        WriteRecord(writer, 0x0003,
        [
            .. BitConverter.GetBytes(row), .. BitConverter.GetBytes(column),
            0, 0, 0, .. BitConverter.GetBytes(value)
        ]);

    private static void WriteRecord(BinaryWriter writer, ushort id, byte[] data)
    {
        writer.Write(id);
        writer.Write((ushort)data.Length);
        writer.Write(data);
    }
}
