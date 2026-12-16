using System.Text;

namespace NextWin.Core.Phone;

/// <summary>
/// A small QR encoder (ISO/IEC 18004): bytes, error correction level M, versions 1 to 20. Enough for a pairing link, and it
/// keeps the app free of packages.
/// </summary>
public sealed class QrCode
{
    // Level M, versions 1..20: error correction bytes per block, number of blocks.
    private static readonly int[] EccPerBlock = { 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26 };
    private static readonly int[] Blocks = { 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16 };

    private readonly bool[,] _dark;
    private readonly bool[,] _function;

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _function = new bool[Size, Size];
    }

    public int Version { get; }
    /// <summary>Modules per side, without the quiet zone (4 modules on every side belong around it).</summary>
    public int Size { get; }
    public bool this[int x, int y] => _dark[y, x];

    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (int v = 1; v <= Blocks.Length; v++)
        {
            int capacity = DataBytes(v);
            int header = 4 + (v < 10 ? 8 : 16);
            if ((header + data.Length * 8 + 7) / 8 > capacity) continue;
            var qr = new QrCode(v);
            qr.Build(Codewords(data, v, capacity));
            return qr;
        }
        throw new ArgumentException("Too long for a QR code.", nameof(text));
    }

    private static int RawModules(int v)
    {
        int n = (16 * v + 128) * v + 64;
        if (v >= 2)
        {
            int align = v / 7 + 2;
            n -= (25 * align - 10) * align - 55;
            if (v >= 7) n -= 36;
        }
        return n;
    }

    private static int DataBytes(int v) => RawModules(v) / 8 - EccPerBlock[v - 1] * Blocks[v - 1];

    private static byte[] Codewords(byte[] data, int version, int capacity)
    {
        var bits = new List<bool>(capacity * 8);
        void Put(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Put(4, 4); // byte mode
        Put(data.Length, version < 10 ? 8 : 16);
        foreach (var b in data) Put(b, 8);
        Put(0, Math.Min(4, capacity * 8 - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (int pad = 0xEC; bits.Count < capacity * 8; pad ^= 0xEC ^ 0x11) Put(pad, 8);
        var bytes = new byte[capacity];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) bytes[i >> 3] |= (byte)(0x80 >> (i & 7));

        // Split into blocks (the last ones hold one byte more), add error correction, interleave.
        int blocks = Blocks[version - 1], ecc = EccPerBlock[version - 1], raw = RawModules(version) / 8;
        int shortBlocks = blocks - raw % blocks, shortData = raw / blocks - ecc;
        var generator = Generator(ecc);
        var dataBlocks = new List<byte[]>();
        var eccBlocks = new List<byte[]>();
        for (int b = 0, at = 0; b < blocks; b++)
        {
            int len = shortData + (b < shortBlocks ? 0 : 1);
            var d = bytes.AsSpan(at, len).ToArray();
            at += len;
            dataBlocks.Add(d);
            eccBlocks.Add(Remainder(d, generator));
        }
        var result = new List<byte>(raw);
        for (int i = 0; i <= shortData; i++) foreach (var d in dataBlocks) if (i < d.Length) result.Add(d[i]);
        for (int i = 0; i < ecc; i++) foreach (var e in eccBlocks) result.Add(e[i]);
        return result.ToArray();
    }

    private static int Multiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--) z = (z << 1) ^ ((z >> 7) * 0x11D) ^ (((y >> i) & 1) * x);
        return z;
    }

    private static byte[] Generator(int degree)
    {
        var g = new byte[degree];
        g[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                g[j] = (byte)Multiply(g[j], root);
                if (j + 1 < degree) g[j] ^= g[j + 1];
            }
            root = Multiply(root, 2);
        }
        return g;
    }

    private static byte[] Remainder(byte[] data, byte[] generator)
    {
        var r = new byte[generator.Length];
        foreach (var b in data)
        {
            int factor = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= (byte)Multiply(generator[i], factor);
        }
        return r;
    }

    private void Set(int x, int y, bool dark) { _dark[y, x] = dark; _function[y, x] = true; }

    private void Build(byte[] codewords)
    {
        for (int i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        Finder(3, 3); Finder(Size - 4, 3); Finder(3, Size - 4);
        var align = AlignmentPositions();
        for (int i = 0; i < align.Length; i++)
            for (int j = 0; j < align.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == align.Length - 1) || (i == align.Length - 1 && j == 0)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++) Set(align[i] + dx, align[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        Format(0); // reserves the place
        VersionBits();

        // Data in two-column strips from the right, up and down in turn.
        int bit = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    int y = ((right + 1) & 2) == 0 ? Size - 1 - vert : vert;
                    if (_function[y, x] || bit >= codewords.Length * 8) continue;
                    _dark[y, x] = ((codewords[bit >> 3] >> (7 - (bit & 7))) & 1) != 0;
                    bit++;
                }
        }

        int best = 0, bestScore = int.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            Mask(m); Format(m);
            int score = Penalty();
            if (score < bestScore) { bestScore = score; best = m; }
            Mask(m); // the same again undoes it
        }
        Mask(best); Format(best);
    }

    private void Finder(int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy, d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (x >= 0 && x < Size && y >= 0 && y < Size) Set(x, y, d != 2 && d != 4);
            }
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1) return Array.Empty<int>();
        int count = Version / 7 + 2;
        int step = (Version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var r = new int[count];
        r[0] = 6;
        for (int i = count - 1, pos = Size - 7; i >= 1; i--, pos -= step) r[i] = pos;
        return r;
    }

    private void Format(int mask)
    {
        int data = mask; // level M = 00
        int rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        for (int i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6)); Set(8, 8, Bit(7)); Set(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
        for (int i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private void VersionBits()
    {
        if (Version < 7) return;
        int rem = Version;
        for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = (Version << 12) | rem;
        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, dark); Set(b, a, dark);
        }
    }

    private void Mask(int m)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                if (_function[y, x]) continue;
                bool flip = m switch
                {
                    0 => (x + y) % 2 == 0, 1 => y % 2 == 0, 2 => x % 3 == 0, 3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0, 5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0, _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };
                if (flip) _dark[y, x] = !_dark[y, x];
            }
    }

    /// <summary>How hard the pattern is to read: long runs, finder look-alikes, blocks of one colour, imbalance.</summary>
    private int Penalty()
    {
        int score = 0, darkCount = 0;
        for (int dir = 0; dir < 2; dir++)
            for (int a = 0; a < Size; a++)
            {
                int run = 0, window = 0;
                bool last = false;
                for (int b = 0; b < Size; b++)
                {
                    bool d = dir == 0 ? _dark[a, b] : _dark[b, a];
                    run = b > 0 && d == last ? run + 1 : 1;
                    last = d;
                    if (run == 5) score += 3; else if (run > 5) score++;
                    window = ((window << 1) | (d ? 1 : 0)) & 0x7FF;
                    if (b >= 10 && window is 0b10111010000 or 0b00001011101) score += 40;
                    if (dir == 0 && d) darkCount++;
                }
            }
        for (int y = 0; y < Size - 1; y++)
            for (int x = 0; x < Size - 1; x++)
                if (_dark[y, x] == _dark[y, x + 1] && _dark[y, x] == _dark[y + 1, x] && _dark[y, x] == _dark[y + 1, x + 1]) score += 3;
        int total = Size * Size;
        return score + (int)(Math.Abs(darkCount * 20L - total * 10L) / total) * 10;
    }
}
