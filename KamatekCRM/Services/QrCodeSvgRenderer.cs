using System;
using System.Collections.Generic;
using System.Text;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Harici NuGet gerektirmeyen saf C# QR kod SVG üreteci (ISO/IEC 18004 Byte Mode, EC Level M, Sürüm 1-4).
    /// GF(256) 0x11D Reed-Solomon hata düzeltme + finder/timing/dark-module yerleşimi.
    /// </summary>
    // @anchor: pure-csharp-qr-svg-renderer-p5a
    public static class QrCodeSvgRenderer
    {
        private readonly record struct QrSpec(int Version, int Size, int DataCodewords, int EccCodewords, int[] AlignCenters);

        private static readonly QrSpec[] Specs =
        [
            new(1, 21, 16, 10, []),
            new(2, 25, 28, 16, [6, 18]),
            new(3, 29, 44, 26, [6, 22]),
            new(4, 33, 64, 36, [6, 26])
        ];

        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrCodeSvgRenderer()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++)
                GfExp[i] = GfExp[i - 255];
        }

        public static string RenderSvg(string payload, int pixelSize = 120)
        {
            var matrix = EncodeMatrix(payload ?? string.Empty);
            int n = matrix.GetLength(0);
            int quiet = 2;
            int total = n + quiet * 2;
            var sb = new StringBuilder(total * total * 8);
            sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {total} {total}\" width=\"{pixelSize}\" height=\"{pixelSize}\">");
            sb.Append($"<rect width=\"{total}\" height=\"{total}\" fill=\"#FFFFFF\"/>");
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    if (matrix[r, c])
                        sb.Append($"<rect x=\"{c + quiet}\" y=\"{r + quiet}\" width=\"1\" height=\"1\" fill=\"#000000\"/>");
                }
            }
            sb.Append("</svg>");
            return sb.ToString();
        }

        public static bool[,] EncodeMatrix(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var spec = Specs[^1];
            foreach (var s in Specs)
            {
                // Byte mode: 4-bit mode + 8-bit length + 8*len + 4-bit terminator
                if (bytes.Length + 2 <= s.DataCodewords)
                {
                    spec = s;
                    break;
                }
            }

            int maxBytes = spec.DataCodewords - 2;
            if (bytes.Length > maxBytes)
                bytes = bytes[..maxBytes];

            var data = BuildDataCodewords(bytes, spec.DataCodewords);
            var ecc = ComputeReedSolomon(data, spec.EccCodewords);

            var allBits = new List<bool>((data.Length + ecc.Length) * 8);
            foreach (var b in data) AppendBits(allBits, b, 8);
            foreach (var b in ecc) AppendBits(allBits, b, 8);

            var modules = new bool[spec.Size, spec.Size];
            var reserved = new bool[spec.Size, spec.Size];

            PlaceFinder(modules, reserved, 0, 0);
            PlaceFinder(modules, reserved, 0, spec.Size - 7);
            PlaceFinder(modules, reserved, spec.Size - 7, 0);

            foreach (var r in spec.AlignCenters)
            {
                foreach (var c in spec.AlignCenters)
                {
                    if ((r == 6 && c == 6) || (r == 6 && c == spec.Size - 7) || (r == spec.Size - 7 && c == 6))
                        continue;
                    PlaceAlignment(modules, reserved, r, c);
                }
            }

            for (int i = 8; i < spec.Size - 8; i++)
            {
                bool dark = (i % 2) == 0;
                modules[6, i] = dark; reserved[6, i] = true;
                modules[i, 6] = dark; reserved[i, 6] = true;
            }

            // Dark module & reserve format info
            modules[spec.Size - 8, 8] = true;
            reserved[spec.Size - 8, 8] = true;
            for (int i = 0; i < 9; i++)
            {
                reserved[8, i] = true;
                reserved[i, 8] = true;
            }
            for (int i = 0; i < 8; i++)
            {
                reserved[8, spec.Size - 1 - i] = true;
                reserved[spec.Size - 1 - i, 8] = true;
            }

            // Zigzag data placement with mask 0 ((r + c) % 2 == 0)
            int bitIdx = 0;
            bool upward = true;
            for (int right = spec.Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < spec.Size; vert++)
                {
                    int r = upward ? spec.Size - 1 - vert : vert;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int c = right - dx;
                        if (reserved[r, c]) continue;
                        bool bit = bitIdx < allBits.Count && allBits[bitIdx++];
                        if (((r + c) % 2) == 0) bit = !bit;
                        modules[r, c] = bit;
                    }
                }
                upward = !upward;
            }

            // Format info for EC Level M (00), Mask 0 (000) -> 0x5412 masked BCH
            WriteFormatInfo(modules, spec.Size, 0x5412);
            return modules;
        }

        private static byte[] BuildDataCodewords(byte[] payload, int capacity)
        {
            var bits = new List<bool>(capacity * 8);
            AppendBits(bits, 0b0100, 4); // Byte mode
            AppendBits(bits, payload.Length, 8);
            foreach (var b in payload) AppendBits(bits, b, 8);

            int terminator = Math.Min(4, capacity * 8 - bits.Count);
            AppendBits(bits, 0, terminator);
            while (bits.Count % 8 != 0) bits.Add(false);

            var bytes = new byte[capacity];
            int count = bits.Count / 8;
            for (int i = 0; i < count; i++)
            {
                byte v = 0;
                for (int b = 0; b < 8; b++)
                    if (bits[i * 8 + b]) v |= (byte)(1 << (7 - b));
                bytes[i] = v;
            }

            byte[] pads = [0xEC, 0x11];
            for (int i = count; i < capacity; i++)
                bytes[i] = pads[(i - count) % 2];

            return bytes;
        }

        private static byte[] ComputeReedSolomon(byte[] data, int eccLen)
        {
            var gen = new byte[eccLen + 1];
            gen[0] = 1;
            for (int i = 0; i < eccLen; i++)
            {
                byte root = GfExp[i];
                for (int j = eccLen; j >= 1; j--)
                    gen[j] = (byte)(gen[j] ^ GfMul(gen[j - 1], root));
            }

            var ecc = new byte[eccLen];
            foreach (var d in data)
            {
                byte factor = (byte)(d ^ ecc[0]);
                Array.Copy(ecc, 1, ecc, 0, eccLen - 1);
                ecc[eccLen - 1] = 0;
                for (int j = 0; j < eccLen; j++)
                    ecc[j] = (byte)(ecc[j] ^ GfMul(gen[j + 1], factor));
            }
            return ecc;
        }

        private static byte GfMul(byte a, byte b) =>
            (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

        private static void AppendBits(List<bool> list, int value, int bitCount)
        {
            for (int i = bitCount - 1; i >= 0; i--)
                list.Add(((value >> i) & 1) != 0);
        }

        private static void PlaceFinder(bool[,] m, bool[,] res, int row, int col)
        {
            int n = m.GetLength(0);
            for (int dr = -1; dr <= 7; dr++)
            {
                for (int dc = -1; dc <= 7; dc++)
                {
                    int r = row + dr, c = col + dc;
                    if (r < 0 || c < 0 || r >= n || c >= n) continue;
                    res[r, c] = true;
                    bool inOuter = dr is >= 0 and <= 6 && dc is >= 0 and <= 6;
                    bool dark = inOuter && (dr is 0 or 6 || dc is 0 or 6 || (dr is >= 2 and <= 4 && dc is >= 2 and <= 4));
                    m[r, c] = dark;
                }
            }
        }

        private static void PlaceAlignment(bool[,] m, bool[,] res, int cr, int cc)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    int r = cr + dr, c = cc + dc;
                    res[r, c] = true;
                    m[r, c] = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                }
            }
        }

        private static void WriteFormatInfo(bool[,] m, int n, int formatBits)
        {
            for (int i = 0; i < 6; i++) m[8, i] = ((formatBits >> (14 - i)) & 1) != 0;
            m[8, 7] = ((formatBits >> 8) & 1) != 0;
            m[8, 8] = ((formatBits >> 7) & 1) != 0;
            m[7, 8] = ((formatBits >> 6) & 1) != 0;
            for (int i = 0; i < 6; i++) m[5 - i, 8] = ((formatBits >> (5 - i)) & 1) != 0;

            for (int i = 0; i < 8; i++) m[8, n - 1 - i] = ((formatBits >> i) & 1) != 0;
            for (int i = 0; i < 7; i++) m[n - 7 + i, 8] = ((formatBits >> (14 - i)) & 1) != 0;
        }
    }
}
