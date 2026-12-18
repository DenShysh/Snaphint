using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Snaphint
{
    /// <summary>
    /// Adds text chunks to a PNG file (WPF's metadata API can't write UTF-8 iTXt reliably).
    /// Each entry becomes an uncompressed iTXt chunk, placed right after the IHDR header.
    /// </summary>
    internal static class PngText
    {
        public static byte[] Insert(byte[] png, IEnumerable<(string Keyword, string Text)> entries)
        {
            // Signature (8) + IHDR chunk (4 length + 4 type + 13 data + 4 CRC).
            const int AfterHeader = 8 + 25;
            if (png.Length < AfterHeader || Encoding.ASCII.GetString(png, 12, 4) != "IHDR")
                throw new InvalidDataException("Not a PNG");

            using var output = new MemoryStream(png.Length + 512);
            output.Write(png, 0, AfterHeader);
            foreach (var (keyword, text) in entries)
            {
                if (string.IsNullOrEmpty(text)) continue;
                // iTXt: keyword \0, compression flag 0, method 0, language "" \0, translated keyword "" \0, UTF-8 text.
                var data = new MemoryStream();
                var key = Encoding.ASCII.GetBytes(keyword);
                data.Write(key, 0, key.Length);
                data.Write(new byte[] { 0, 0, 0, 0, 0 }, 0, 5);
                var value = Encoding.UTF8.GetBytes(text);
                data.Write(value, 0, value.Length);
                WriteChunk(output, "iTXt", data.ToArray());
            }
            output.Write(png, AfterHeader, png.Length - AfterHeader);
            return output.ToArray();
        }

        private static void WriteChunk(Stream output, string type, byte[] data)
        {
            WriteUInt32(output, (uint)data.Length);
            var typeBytes = Encoding.ASCII.GetBytes(type);
            output.Write(typeBytes, 0, 4);
            output.Write(data, 0, data.Length);
            uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
            WriteUInt32(output, crc);
        }

        private static void WriteUInt32(Stream output, uint value)
        {
            output.WriteByte((byte)(value >> 24));
            output.WriteByte((byte)(value >> 16));
            output.WriteByte((byte)(value >> 8));
            output.WriteByte((byte)value);
        }

        private static readonly uint[] Table = BuildTable();

        private static uint[] BuildTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        private static uint Crc(uint crc, byte[] bytes)
        {
            foreach (var b in bytes) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
