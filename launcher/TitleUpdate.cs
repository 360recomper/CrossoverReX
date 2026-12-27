using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MKVSDCLauncher;

/// <summary>Title update 1. The recomp is built from the disc's default.xex with TU1 applied, so the player needs both:
/// their disc and their own TU1 package. The package's default.xexp is applied to the disc's default.xex (a C# port of
/// tools/xex_tu.py) and its data files go to update\, which the game mounts as update:. The disc's own default.xex is
/// kept as default.xex.disc; nothing else in the game files changes.</summary>
public static class TitleUpdate
{
    public const uint DiscVersion = 0x00000001, TuVersion = 0x00000101;   // 0.0.0.1 -> 0.0.1.1
    public static string PatchedXex => Path.Combine(Paths.Assets, "default.xex");

    /// <summary>True when default.xex is the updated one and update\ has its files.</summary>
    public static bool Installed
    {
        get
        {
            try
            {
                return ReadVersion(PatchedXex) == TuVersion &&
                       File.Exists(Path.Combine(Paths.Update, "Localization", "Coalesced.eng"));
            }
            catch { return false; }
        }
    }

    /// <summary>Applies the package to the game files. Every step is checked before a file is replaced.</summary>
    public static void Install(string package, string assets, string update, CancellationToken ct)
    {
        var xexPath = Path.Combine(assets, "default.xex");
        var discPath = xexPath + ".disc";
        if (!File.Exists(xexPath)) throw new InvalidDataException("Install the disc image first.");
        var tmp = update + ".partial";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        try
        {
            using (var pkg = new Stfs(package))
            {
                if (pkg.TitleId != Setup.TitleId)
                    throw new InvalidDataException($"This package is for another game (title {pkg.TitleId:X8}).");
                pkg.Extract(tmp, ct);
            }
            var xexp = Path.Combine(tmp, "default.xexp");
            if (!File.Exists(xexp)) throw new InvalidDataException("This package is not the game's title update (no default.xexp).");
            if (ReadVersion(xexPath) != TuVersion)
            {
                if (ReadVersion(xexPath) != DiscVersion)
                    throw new InvalidDataException("default.xex is neither the disc's version nor title update 1.");
                var patched = Patch(File.ReadAllBytes(xexPath), File.ReadAllBytes(xexp));
                ct.ThrowIfCancellationRequested();
                File.WriteAllBytes(xexPath + ".new", patched);
                if (ReadVersion(xexPath + ".new") != TuVersion) throw new InvalidDataException("This is not title update 1.");
                File.Move(xexPath, discPath, true);
                File.Move(xexPath + ".new", xexPath);
            }
            // Never leave the .xexp where the game can see it: it would be applied a second time.
            File.Delete(xexp);
            if (Directory.Exists(update)) Directory.Delete(update, true);
            Directory.Move(tmp, update);
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
    }

    static uint BE(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt32BigEndian(d[o..]);

    /// <summary>The version word of a xex's execution info.</summary>
    static uint ReadVersion(string path)
    {
        using var f = File.OpenRead(path);
        var h = new byte[(int)Math.Min(f.Length, 0x10000)];
        f.ReadExactly(h);
        if (BE(h, 0) != 0x58455832) throw new InvalidDataException("not a xex");
        return BE(h, Opt(h, 0x40006) + 4);
    }

    static int Opt(byte[] h, uint key)
    {
        int n = (int)BE(h, 0x14);
        for (int i = 0; i < n; i++)
            if (BE(h, 0x18 + i * 8) == key) return (int)BE(h, 0x1C + i * 8);
        throw new InvalidDataException($"xex header {key:X} missing");
    }

    // ---- tools/xex_tu.py ----

    // Public retail XEX2 key, the constant every Xbox 360 tool uses (rexglue-sdk xex_module.cpp).
    static readonly byte[] Retail = Convert.FromHexString("20B185A59D28FDC340583FBB0896BF91");

    static byte[] AesDec(byte[] key, byte[] data, CipherMode mode)
    {
        using var a = Aes.Create();
        a.Key = key;
        int n = data.Length & ~15;
        var r = mode == CipherMode.ECB ? a.DecryptEcb(data.AsSpan(0, n), PaddingMode.None)
                                       : a.DecryptCbc(data.AsSpan(0, n), new byte[16], PaddingMode.None);
        if (n == data.Length) return r;
        var all = new byte[data.Length];
        r.CopyTo(all, 0);
        data.AsSpan(n).CopyTo(all.AsSpan(n));
        return all;
    }

    sealed class Xex
    {
        public byte[] Hdr, Data;
        public Xex(byte[] raw)
        {
            if (raw.Length < 0x100 || BE(raw, 0) != 0x58455832) throw new InvalidDataException("not a xex");
            int h = (int)BE(raw, 8);
            Hdr = raw[..h];
            Data = raw[h..];
        }
        int Sec => (int)BE(Hdr, 0x10);
        public int ImageSize => (int)BE(Hdr, Sec + 4);
        public byte[] AesKey => Hdr[(Sec + 0x150)..(Sec + 0x160)];
        public byte[] Rsa => Hdr[(Sec + 8)..(Sec + 0x108)];
        public byte[] SessionKey => AesDec(Retail, AesKey, CipherMode.ECB);
        public int Ffi => Opt(Hdr, 0x3FF);
        public bool Encrypted => BinaryPrimitives.ReadUInt16BigEndian(Hdr.AsSpan(Ffi + 4)) == 1;
        public int Compression => BinaryPrimitives.ReadUInt16BigEndian(Hdr.AsSpan(Ffi + 6));
    }

    /// <summary>The hash-chained blocks of a normally compressed xex or a patch.</summary>
    static IEnumerable<byte[]> Blocks(Xex x, byte[] data)
    {
        int size = (int)BE(x.Hdr, x.Ffi + 12), p = 0;
        var hash = x.Hdr[(x.Ffi + 16)..(x.Ffi + 36)];
        while (size != 0)
        {
            if (size < 24 || p + size > data.Length) throw new InvalidDataException("the file is damaged (block size)");
            var b = data[p..(p + size)];
            if (!SHA1.HashData(b).AsSpan().SequenceEqual(hash)) throw new InvalidDataException("the file is damaged (block hash)");
            yield return b;
            p += size;
            size = (int)BE(b, 0);
            hash = b[4..24];
        }
    }

    static byte[] LoadImage(Xex x)
    {
        var data = x.Encrypted ? AesDec(x.SessionKey, x.Data, CipherMode.CBC) : x.Data;
        var img = new byte[x.ImageSize];
        if (x.Compression == 1)
        {
            int n = ((int)BE(x.Hdr, x.Ffi) - 8) / 8, p = 0, o = 0;
            for (int i = 0; i < n; i++)
            {
                int ds = (int)BE(x.Hdr, x.Ffi + 8 + i * 8), zs = (int)BE(x.Hdr, x.Ffi + 12 + i * 8);
                data.AsSpan(p, ds).CopyTo(img.AsSpan(o));
                p += ds;
                o += ds + zs;
            }
            return img;
        }
        if (x.Compression != 2) throw new InvalidDataException($"xex compression {x.Compression} is not supported");
        using var packed = new MemoryStream();
        foreach (var b in Blocks(x, data))
            for (int q = 24; ;)
            {
                int cs = b[q] << 8 | b[q + 1];
                q += 2;
                if (cs == 0) break;
                packed.Write(b, q, cs);
                q += cs;
            }
        return Lzx.Decompress(packed.ToArray(), img.Length, (int)BE(x.Hdr, x.Ffi + 8), null);
    }

    static void ApplyDelta(byte[] patch, int off, int end, int window, byte[] dest)
    {
        while (off + 12 <= end)
        {
            int old = (int)BE(patch, off), to = (int)BE(patch, off + 4);
            int ulen = patch[off + 8] << 8 | patch[off + 9], clen = patch[off + 10] << 8 | patch[off + 11];
            if (old == 0 && to == 0 && ulen == 0 && clen == 0) break;
            off += 12;
            if (clen == 0) Array.Clear(dest, to, ulen);
            else if (clen == 1) dest.AsSpan(old, ulen).ToArray().CopyTo(dest, to);
            else
            {
                Lzx.Decompress(patch[off..(off + clen)], ulen, window, dest.AsSpan(old, ulen).ToArray()).CopyTo(dest, to);
                off += clen;
            }
        }
    }

    /// <summary>The disc xex + the update's .xexp = a plain (not encrypted, not compressed) updated xex.</summary>
    public static byte[] Patch(byte[] discXex, byte[] xexp)
    {
        var x = new Xex(discXex);
        var p = new Xex(xexp);
        var img = LoadImage(x);
        int d = Opt(p.Hdr, 0x5FF);
        if (!SHA1.HashData(x.Rsa).AsSpan().SequenceEqual(p.Hdr.AsSpan(d + 0xC, 20)))
            throw new InvalidDataException("The title update does not belong to this disc version.");
        var keySrc = p.Hdr[(d + 0x20)..(d + 0x30)];
        int W(int i) => (int)BE(p.Hdr, d + 0x30 + i * 4);
        int hdrSize = W(0), hsOff = W(1), hsSize = W(2), htOff = W(3), isOff = W(4), isSize = W(5), itOff = W(6);
        int oldImage = x.ImageSize, window = (int)BE(p.Hdr, p.Ffi + 8);
        var session = x.SessionKey;

        // The header first: it carries the new image size and keys.
        int tsize = hdrSize != 0 ? hdrSize : htOff + hsSize;
        var hdr = new byte[Math.Max(tsize, x.Hdr.Length)];
        x.Hdr.CopyTo(hdr, 0);
        if (hsOff != 0) x.Hdr.AsSpan(hsOff, hsSize).CopyTo(hdr.AsSpan(htOff));
        Array.Clear(hdr, tsize, hdr.Length - tsize);
        int clen = p.Hdr[d + 0x4C + 10] << 8 | p.Hdr[d + 0x4C + 11];
        ApplyDelta(p.Hdr, d + 0x4C, d + 0x4C + clen + 0xC, window, hdr);
        x.Hdr = hdr[..tsize];

        var newSession = x.SessionKey;
        if (!AesDec(newSession, keySrc, CipherMode.ECB).AsSpan().SequenceEqual(session))
            throw new InvalidDataException("The title update's key does not match this disc.");
        if (x.ImageSize > img.Length) Array.Resize(ref img, x.ImageSize);
        var data = p.Encrypted ? AesDec(AesDec(newSession, p.AesKey, CipherMode.ECB), p.Data, CipherMode.CBC) : p.Data;
        if (isOff != 0) img.AsSpan(isOff, isSize).ToArray().CopyTo(img, itOff);
        int tgt = itOff + isSize;
        if (tgt < oldImage) Array.Clear(img, tgt, oldImage - tgt);
        foreach (var b in Blocks(p, data)) ApplyDelta(b, 24, b.Length, window, img);
        Array.Resize(ref img, x.ImageSize);

        // File format info: no encryption, basic compression, one block.
        int o = x.Ffi, info = (int)BE(x.Hdr, o);
        if (info < 16) throw new InvalidDataException("xex file format info too small");
        Array.Clear(x.Hdr, o, info);
        BinaryPrimitives.WriteUInt32BigEndian(x.Hdr.AsSpan(o), 16);
        BinaryPrimitives.WriteUInt16BigEndian(x.Hdr.AsSpan(o + 6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(x.Hdr.AsSpan(o + 8), (uint)img.Length);
        var r = new byte[x.Hdr.Length + img.Length];
        x.Hdr.CopyTo(r, 0);
        img.CopyTo(r, x.Hdr.Length);
        return r;
    }

    /// <summary>LZX as Xbox 360 executables use it (libmspack's lzxd, without the Intel call translation).</summary>
    sealed class Lzx
    {
        static readonly int[] Extra = new int[52], Base = new int[52];
        static Lzx()
        {
            for (int i = 0, j = 0; i < 52; i += 2) { Extra[i] = Extra[i + 1] = j; if (i != 0 && j < 17) j++; }
            for (int i = 0, j = 0; i < 52; i++) { Base[i] = j; j += 1 << Extra[i]; }
        }

        readonly byte[] d;
        int pos, left;
        ulong buf;
        Lzx(byte[] data) => d = data;

        void Ensure(int n)
        {
            while (left < n)
            {
                int w = (pos < d.Length ? d[pos] : 0) | (pos + 1 < d.Length ? d[pos + 1] << 8 : 0);
                pos += 2;
                buf = buf << 16 | (uint)w;
                left += 16;
            }
        }
        int Bits(int n)
        {
            if (n == 0) return 0;
            Ensure(n);
            left -= n;
            int v = (int)(buf >> left);
            buf &= (1UL << left) - 1;
            return v;
        }
        int Sym(int[] t)
        {
            Ensure(16);
            int v = t[(int)(buf >> (left - 16))];
            if (v < 0) throw new InvalidDataException("the file is damaged (lzx code)");
            left -= v & 31;
            buf &= (1UL << left) - 1;
            return v >> 5;
        }
        static int[] Table(int[] lens)
        {
            var t = new int[65536];
            Array.Fill(t, -1);
            int code = 0;
            for (int ln = 1; ln <= 16; ln++, code <<= 1)
                for (int s = 0; s < lens.Length; s++)
                    if (lens[s] == ln)
                    {
                        int a = code << (16 - ln), b = (code + 1) << (16 - ln);
                        if (b > 65536) throw new InvalidDataException("the file is damaged (lzx table)");
                        Array.Fill(t, s << 5 | ln, a, b - a);
                        code++;
                    }
            return t;
        }
        void Lengths(int[] lens, int first, int last)
        {
            var pl = new int[20];
            for (int i = 0; i < 20; i++) pl[i] = Bits(4);
            var pre = Table(pl);
            for (int x = first; x < last;)
            {
                int z = Sym(pre), run = 1, v = 0;
                if (z == 17) run = Bits(4) + 4;
                else if (z == 18) run = Bits(5) + 20;
                else
                {
                    if (z == 19) { run = Bits(1) + 4; z = Sym(pre); }
                    v = lens[x] - z;
                    if (v < 0) v += 17;
                }
                while (run-- > 0) lens[x++] = v;
            }
        }

        public static byte[] Decompress(byte[] data, int outLen, int window, byte[]? reference) => new Lzx(data).Run(outLen, window, reference);

        byte[] Run(int outLen, int wsize, byte[]? reference)
        {
            // The reference (the old data of a delta) sits right before the output, like the end of the window.
            int pre = reference?.Length ?? 0;
            var o = new byte[pre + outLen + 512];
            reference?.CopyTo(o, 0);
            int slots = System.Numerics.BitOperations.Log2((uint)wsize) switch
            { 15 => 30, 16 => 32, 17 => 34, 18 => 36, 19 => 38, 20 => 42, 21 => 50, _ => throw new InvalidDataException("lzx window size") };
            var main = new int[256 + slots * 8];
            var len = new int[250];
            int[] mt = Array.Empty<int>(), lt = Array.Empty<int>(), at = Array.Empty<int>();
            int r0 = 1, r1 = 1, r2 = 1, type = 0, rem = 0, blockLen = 0, total = 0;
            if (Bits(1) != 0) { Bits(16); Bits(16); }
            while (total < outLen)
            {
                int frameEnd = total + Math.Min(32768, outLen - total);
                while (total < frameEnd)
                {
                    if (rem == 0)
                    {
                        if (type == 3 && (blockLen & 1) != 0) pos++;
                        type = Bits(3);
                        int hi = Bits(16);
                        rem = blockLen = hi << 8 | Bits(8);
                        if (type == 2) { var al = new int[8]; for (int i = 0; i < 8; i++) al[i] = Bits(3); at = Table(al); }
                        if (type is 1 or 2)
                        {
                            Lengths(main, 0, 256);
                            Lengths(main, 256, main.Length);
                            mt = Table(main);
                            Lengths(len, 0, 249);
                            lt = Table(len);
                        }
                        else if (type == 3)
                        {
                            if (left == 0) Ensure(16);
                            left = 0; buf = 0;
                            r0 = BitConverter.ToInt32(d, pos); r1 = BitConverter.ToInt32(d, pos + 4); r2 = BitConverter.ToInt32(d, pos + 8);
                            pos += 12;
                        }
                        else throw new InvalidDataException("the file is damaged (lzx block)");
                    }
                    int run = Math.Min(rem, frameEnd - total);
                    rem -= run;
                    if (type == 3)
                    {
                        Array.Copy(d, pos, o, pre + total, run);
                        pos += run;
                        total += run;
                        continue;
                    }
                    while (run > 0)
                    {
                        int m = Sym(mt);
                        if (m < 256) { o[pre + total++] = (byte)m; run--; continue; }
                        m -= 256;
                        int n = m & 7;
                        if (n == 7) n += Sym(lt);
                        n += 2;
                        int mo = m >> 3;
                        if (mo > 2)
                        {
                            int ex = Extra[mo];
                            int off = Base[mo] - 2;
                            if (type == 2 && ex >= 3) { if (ex > 3) off += Bits(ex - 3) << 3; off += Sym(at); }
                            else if (ex > 0) off += Bits(ex);
                            else off = 1;
                            mo = off;
                            r2 = r1; r1 = r0; r0 = mo;
                        }
                        else if (mo == 0) mo = r0;
                        else if (mo == 1) { mo = r1; r1 = r0; r0 = mo; }
                        else { mo = r2; r2 = r0; r0 = mo; }
                        int at2 = pre + total;
                        if (mo <= 0 || mo > wsize || n > o.Length - at2) throw new InvalidDataException("the file is damaged (lzx match)");
                        // Before the start of the window everything is zero.
                        for (int i = 0; i < n; i++, at2++) o[at2] = at2 >= mo ? o[at2 - mo] : (byte)0;
                        run -= n;
                        total += n;
                    }
                    if (run < 0)
                    {
                        if (-run > rem) throw new InvalidDataException("the file is damaged (lzx overrun)");
                        rem += run;
                    }
                }
                if (total != frameEnd) throw new InvalidDataException("the file is damaged (lzx frame)");
                if (left > 0) Ensure(16);
                if ((left & 15) != 0) Bits(left & 15);
            }
            return o[pre..(pre + outLen)];
        }
    }
}
