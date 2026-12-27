using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using QRCoder;

namespace Campuchia;

internal static class VietQr
{
    internal const long MaxAmount = 9_999_999_999_999;

    private const int Scale = 8;

    private const int LabelWidth = 256;

    private const int LabelHeight = 28;

    private static readonly byte[] Label = ReadLabel();


    internal static byte[] Render(string account, long amount, string reference, bool test = true)
    {
        using var qr = QRCodeGenerator.GenerateQrCode(Payload(account, amount, reference), QRCodeGenerator.ECCLevel.M);

        var side = qr.ModuleMatrix.Count * Scale;

        var labelHeight = test ? LabelHeight : 0;

        var height = side + labelHeight;

        var left = (side - LabelWidth) / 2;

        var scanlines = new byte[height * (side + 1)];

        for (var y = 0; y < height; y++)
        {
            var row = scanlines.AsSpan(y * (side + 1) + 1, side);

            row.Fill(255);

            if (y < labelHeight)
            {
                for (var x = 0; x < LabelWidth; x++)
                    if ((Label[(y * LabelWidth + x) / 8] & (128 >> (x % 8))) != 0)
                        row[left + x] = 0;
            }
            else
            {
                var modules = qr.ModuleMatrix[(y - labelHeight) / Scale];

                for (var x = 0; x < modules.Length; x++)
                    if (modules[x])
                        row.Slice(x * Scale, Scale).Clear();
            }
        }

        using var png = new MemoryStream();

        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        var header = new byte[13];

        BinaryPrimitives.WriteInt32BigEndian(header, side);

        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);

        header[8] = 8;

        WriteChunk(png, "IHDR"u8, header);

        using var compressed = new MemoryStream();

        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(scanlines);

        WriteChunk(png, "IDAT"u8, compressed.ToArray());

        WriteChunk(png, "IEND"u8, []);

        return png.ToArray();
    }

    internal static string Payload(string account, long amount, string reference)
    {
        var bankAccount = Tag("00", "970423") + Tag("01", account);

        var destination = Tag("00", "A000000727") + Tag("01", bankAccount) + Tag("02", "QRIBFTTA");

        var payload = "000201010212" + Tag("38", destination) + "5303704" +
            Tag("54", amount.ToString(CultureInfo.InvariantCulture)) + "5802VN" + Tag("62", Tag("08", reference)) + "6304";

        ushort crc = 0xffff;

        foreach (var character in payload)
        {
            crc ^= (ushort)(character << 8);

            for (var bit = 0; bit < 8; bit++)
                crc = (ushort)((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021));
        }

        return payload + crc.ToString("X4", CultureInfo.InvariantCulture);
    }


    private static string Tag(string tag, string ascii) => FormattableString.Invariant($"{tag}{ascii.Length:D2}{ascii}");

    private static byte[] ReadLabel()
    {
        // One bit per pixel, most significant bit first. The embedded label reads
        // “Thử nghiệm · Không chuyển tiền thật” and needs no installed server font.
        using var resource = typeof(VietQr).Assembly.GetManifestResourceStream("Campuchia.TestQrLabel.bin")!;

        var mask = new byte[LabelWidth * LabelHeight / 8];

        resource.ReadExactly(mask);

        return mask;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> field = stackalloc byte[4];

        BinaryPrimitives.WriteInt32BigEndian(field, data.Length);

        stream.Write(field);

        stream.Write(type);

        stream.Write(data);

        var crc = UpdateCrc(UpdateCrc(uint.MaxValue, type), data);

        BinaryPrimitives.WriteUInt32BigEndian(field, ~crc);

        stream.Write(field);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= value;

            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }

        return crc;
    }
}
