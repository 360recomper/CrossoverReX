"""XEX2 image loader + title-update (xexp) delta patcher, pure Python (port of the SDK's
XexModule::ReadImage / ApplyPatch, libmspack lzxd). Read-only on its inputs.

  python -I tools/xex_tu.py image <default.xex> <out.bin> [--patch default.xexp] [--xex out.xex]

Writes the loaded image (base_address .. +image_size) and, with --xex, a plain XEX
(no encryption, basic compression) of the same image + header, which the SDK/codegen loads
like the original, without needing the .xexp beside it. Prints header facts.
"""
import hashlib
import struct
import sys

from Crypto.Cipher import AES

RETAIL_KEY = bytes.fromhex('20B185A59D28FDC340583FBB0896BF91')
DEVKIT_KEY = bytes(16)

# ---------------------------------------------------------------- LZX (libmspack lzxd, is_delta=0)
EXTRA_BITS = []
POSITION_BASE = []
_j = 0
for _i in range(0, 52, 2):
    EXTRA_BITS += [_j, _j]
    if _i != 0 and _j < 17:
        _j += 1
_j = 0
for _i in range(52):
    POSITION_BASE.append(_j)
    _j += 1 << EXTRA_BITS[_i]
POSN_SLOTS = {15: 30, 16: 32, 17: 34, 18: 36, 19: 38, 20: 42, 21: 50}


def make_table(lens):
    """Canonical Huffman, MSB-first, 16-bit direct lookup: entry = sym << 5 | len."""
    tbl = [-1] * 65536
    code = 0
    for ln in range(1, 17):
        for sym, l in enumerate(lens):
            if l == ln:
                a = code << (16 - ln)
                b = (code + 1) << (16 - ln)
                if b > 65536:
                    raise ValueError('bad huffman table')
                tbl[a:b] = [sym << 5 | ln] * (b - a)
                code += 1
        code <<= 1
    return tbl


class Lzx:
    def __init__(self, data, window_bits, out_len, ref=None):
        self.d = data
        self.pos = 0
        self.buf = 0
        self.left = 0
        self.wsize = 1 << window_bits
        self.window = bytearray(self.wsize)
        if ref is not None:
            self.window[self.wsize - len(ref):] = ref
        self.out_len = out_len
        self.nmain = 256 + POSN_SLOTS[window_bits] * 8

    def ensure(self, n):
        while self.left < n:
            p = self.pos
            w = (self.d[p] | (self.d[p + 1] << 8)) if p + 1 < len(self.d) else (self.d[p] if p < len(self.d) else 0)
            self.pos = p + 2
            self.buf = (self.buf << 16) | w
            self.left += 16

    def bits(self, n):
        if n == 0:
            return 0
        self.ensure(n)
        self.left -= n
        v = self.buf >> self.left
        self.buf &= (1 << self.left) - 1
        return v

    def sym(self, tbl):
        self.ensure(16)
        v = tbl[self.buf >> (self.left - 16)]
        if v < 0:
            raise ValueError('lzx: bad huffman code')
        self.left -= v & 31
        self.buf &= (1 << self.left) - 1
        return v >> 5

    def read_lengths(self, lens, first, last):
        pre = make_table([self.bits(4) for _ in range(20)])
        x = first
        while x < last:
            z = self.sym(pre)
            if z == 17:
                for _ in range(self.bits(4) + 4):
                    lens[x] = 0
                    x += 1
            elif z == 18:
                for _ in range(self.bits(5) + 20):
                    lens[x] = 0
                    x += 1
            elif z == 19:
                run = self.bits(1) + 4
                z = self.sym(pre)
                z = lens[x] - z
                if z < 0:
                    z += 17
                for _ in range(run):
                    lens[x] = z
                    x += 1
            else:
                z = lens[x] - z
                if z < 0:
                    z += 17
                lens[x] = z
                x += 1

    def run(self):
        out = bytearray()
        win = self.window
        wsize = self.wsize
        wpos = 0
        main_lens = [0] * self.nmain
        len_lens = [0] * 250
        main_t = len_t = align_t = None
        r0 = r1 = r2 = 1
        block_type = 0
        block_rem = 0
        block_len = 0
        if self.bits(1):
            self.bits(16)
            self.bits(16)  # intel E8 file size: not used by XEX streams (PPC code)
        total = 0
        while total < self.out_len:
            frame = min(32768, self.out_len - total)
            frame_end = total + frame
            while total < frame_end:
                if block_rem == 0:
                    if block_type == 3 and (block_len & 1):
                        self.pos += 1
                    block_type = self.bits(3)
                    hi = self.bits(16)
                    lo = self.bits(8)
                    block_rem = block_len = (hi << 8) | lo
                    if block_type == 2:
                        align_t = make_table([self.bits(3) for _ in range(8)])
                    if block_type in (1, 2):
                        self.read_lengths(main_lens, 0, 256)
                        self.read_lengths(main_lens, 256, self.nmain)
                        main_t = make_table(main_lens)
                        self.read_lengths(len_lens, 0, 249)
                        len_t = make_table(len_lens) if any(len_lens) else None
                    elif block_type == 3:
                        if self.left == 0:
                            self.ensure(16)
                        self.left = 0
                        self.buf = 0
                        r0, r1, r2 = struct.unpack_from('<III', self.d, self.pos)
                        self.pos += 12
                    else:
                        raise ValueError('lzx: bad block type %d' % block_type)
                this_run = min(block_rem, frame_end - total)
                block_rem -= this_run
                if block_type == 3:
                    chunk = self.d[self.pos:self.pos + this_run]
                    self.pos += this_run
                    for b in chunk:
                        win[wpos] = b
                        wpos += 1
                    out += chunk
                    total += this_run
                    if wpos >= wsize:
                        wpos -= wsize
                    continue
                aligned = block_type == 2
                while this_run > 0:
                    m = self.sym(main_t)
                    if m < 256:
                        win[wpos] = m
                        wpos += 1
                        if wpos == wsize:
                            wpos = 0
                        out.append(m)
                        this_run -= 1
                        total += 1
                        continue
                    m -= 256
                    mlen = m & 7
                    if mlen == 7:
                        mlen += self.sym(len_t)
                    mlen += 2
                    mo = m >> 3
                    if mo > 2:
                        if not aligned:
                            if mo != 3:
                                mo = POSITION_BASE[mo] - 2 + self.bits(EXTRA_BITS[mo])
                            else:
                                mo = 1
                        else:
                            extra = EXTRA_BITS[mo]
                            off = POSITION_BASE[mo] - 2
                            if extra > 3:
                                off += self.bits(extra - 3) << 3
                                off += self.sym(align_t)
                            elif extra == 3:
                                off += self.sym(align_t)
                            elif extra > 0:
                                off += self.bits(extra)
                            else:
                                off = 1
                            mo = off
                        r2, r1, r0 = r1, r0, mo
                    elif mo == 0:
                        mo = r0
                    elif mo == 1:
                        mo = r1
                        r1 = r0
                        r0 = mo
                    else:
                        mo = r2
                        r2 = r0
                        r0 = mo
                    src = (wpos - mo) % wsize
                    if src + mlen <= wsize and src + mlen <= wpos or src >= wpos + mlen and src + mlen <= wsize:
                        seg = win[src:src + mlen]
                    else:
                        seg = bytearray(mlen)
                        s = src
                        d = wpos
                        for k in range(mlen):
                            win[d] = win[s]
                            seg[k] = win[s]
                            s = (s + 1) % wsize
                            d = (d + 1) % wsize
                        out += seg
                        wpos = d
                        this_run -= mlen
                        total += mlen
                        continue
                    if wpos + mlen > wsize:
                        raise ValueError('lzx: match past window end')
                    win[wpos:wpos + mlen] = seg
                    wpos += mlen
                    if wpos == wsize:
                        wpos = 0
                    out += seg
                    this_run -= mlen
                    total += mlen
                if this_run < 0:
                    if -this_run > block_rem:
                        raise ValueError('lzx: overrun')
                    block_rem += this_run
            if total != frame_end:
                raise ValueError('lzx: frame overrun')
            # re-align to 16 bits after each frame
            if self.left > 0:
                self.ensure(16)
            if self.left & 15:
                self.bits(self.left & 15)
        return bytes(out[:self.out_len])


def lzx_decompress(data, out_len, window_size, ref=None):
    return Lzx(data, window_size.bit_length() - 1, out_len, ref).run()


def lzxdelta_apply(buf, patch, off, end, window_size, dest):
    while off < end:
        old, new, ulen, clen = struct.unpack_from('>IIHH', patch, off)
        if old == 0 and new == 0 and ulen == 0 and clen == 0:
            break
        if clen == 0:
            dest[new:new + ulen] = bytes(ulen)
            off += 12
        elif clen == 1:
            dest[new:new + ulen] = bytes(dest[old:old + ulen])
            off += 12
        else:
            ref = bytes(dest[old:old + ulen])
            dest[new:new + ulen] = lzx_decompress(patch[off + 12:off + 12 + clen], ulen, window_size, ref)
            off += 12 + clen


# ---------------------------------------------------------------- XEX2
def aes_dec(key, data):
    n = len(data) & ~15
    return AES.new(key, AES.MODE_CBC, bytes(16)).decrypt(data[:n]) + data[n:]


class Xex:
    def __init__(self, path):
        self.raw = open(path, 'rb').read()
        if self.raw[:4] != b'XEX2':
            raise ValueError('not XEX2')
        self.flags, self.header_size = struct.unpack_from('>II', self.raw, 4)
        self.hdr = bytearray(self.raw[:self.header_size])
        self.data = self.raw[self.header_size:]

    def opt(self, key):
        sec_off, cnt = struct.unpack_from('>II', self.hdr, 0x10)
        for i in range(cnt):
            k, v = struct.unpack_from('>II', self.hdr, 0x18 + i * 8)
            if k == key:
                return v
        return None

    @property
    def is_patch(self):
        return bool(self.flags & (0x10 | 0x20))  # PATCH_FULL | PATCH_DELTA

    def sec(self):
        off = struct.unpack_from('>I', self.hdr, 0x10)[0]
        return off

    def image_size(self):
        return struct.unpack_from('>I', self.hdr, self.sec() + 4)[0]

    def load_address(self):
        return struct.unpack_from('>I', self.hdr, self.sec() + 0x110)[0]

    def aes_key(self):
        o = self.sec() + 0x150
        return bytes(self.hdr[o:o + 16])

    def rsa(self):
        o = self.sec() + 8
        return bytes(self.hdr[o:o + 0x100])

    def ffi(self):
        o = self.opt(0x3FF)
        info_size, enc, comp = struct.unpack_from('>IHH', self.hdr, o)
        return o, info_size, enc, comp

    def session_key(self, key=RETAIL_KEY):
        return AES.new(key, AES.MODE_ECB).decrypt(self.aes_key())

    def exec_info(self):
        o = self.opt(0x40006)
        return struct.unpack_from('>IIII', self.hdr, o) if o else None

    def load_image(self):
        o, info_size, enc, comp = self.ffi()
        data = aes_dec(self.session_key(), self.data) if enc == 1 else self.data
        size = self.image_size()
        if comp == 1:  # basic
            img = bytearray()
            p = 0
            for i in range((info_size - 8) // 8):
                ds, zs = struct.unpack_from('>II', self.hdr, o + 8 + i * 8)
                img += data[p:p + ds] + bytes(zs)
                p += ds
            return bytearray(img[:size].ljust(size, b'\0'))
        if comp != 2:
            raise ValueError('compression %d not handled' % comp)
        window = struct.unpack_from('>I', self.hdr, o + 8)[0]
        bsize = struct.unpack_from('>I', self.hdr, o + 12)[0]
        bhash = bytes(self.hdr[o + 16:o + 36])
        comp_buf = bytearray()
        p = 0
        while bsize:
            blk = data[p:p + bsize]
            if hashlib.sha1(blk).digest() != bhash:
                raise ValueError('block hash mismatch (wrong key?)')
            nsize = struct.unpack_from('>I', blk, 0)[0]
            nhash = blk[4:24]
            q = 24
            while True:
                cs = (blk[q] << 8) | blk[q + 1]
                q += 2
                if not cs:
                    break
                comp_buf += blk[q:q + cs]
                q += cs
            p += bsize
            bsize, bhash = nsize, nhash
        return bytearray(lzx_decompress(bytes(comp_buf), size, window))


def apply_patch(base, img, patch):
    """base: Xex (header mutated in place), img: bytearray image; patch: Xex (.xexp)."""
    d = patch.opt(0x5FF)
    (size, tgt_ver, src_ver) = struct.unpack_from('>III', patch.hdr, d)
    digest_src = bytes(patch.hdr[d + 0xC:d + 0x20])
    key_src = bytes(patch.hdr[d + 0x20:d + 0x30])
    (tgt_hdr_size, hs_off, hs_size, ht_off, is_off, is_size, it_off) = struct.unpack_from('>7I', patch.hdr, d + 0x30)
    facts = {'digest_ok': hashlib.sha1(base.rsa()).digest() == digest_src,
             'src_ver': src_ver, 'tgt_ver': tgt_ver}
    old_image_size = base.image_size()
    orig_session = base.session_key()
    o, _, _, _ = patch.ffi()
    window = struct.unpack_from('>I', patch.hdr, o + 8)[0]
    hdr = base.hdr
    tsize = tgt_hdr_size or (ht_off + hs_size)
    if tsize > len(hdr):
        hdr += bytes(tsize - len(hdr))
    if hs_off:
        hdr[ht_off:ht_off + hs_size] = bytes(hdr[hs_off:hs_off + hs_size])
    if tsize < len(hdr):
        hdr[tsize:] = bytes(len(hdr) - tsize)
    clen = struct.unpack_from('>H', patch.hdr, d + 0x4C + 10)[0]
    lzxdelta_apply(hdr, bytes(patch.hdr), d + 0x4C, d + 0x4C + clen + 0xC, window, hdr)
    del hdr[tsize:]
    base.header_size = struct.unpack_from('>I', hdr, 8)[0]
    new_session = base.session_key()
    patch_session = AES.new(new_session, AES.MODE_ECB).decrypt(patch.aes_key())
    if AES.new(new_session, AES.MODE_ECB).decrypt(key_src) != orig_session:
        raise ValueError('patch image key does not match base')
    new_image_size = base.image_size()
    if new_image_size > len(img):
        img += bytes(new_image_size - len(img))
    _, _, enc, _ = patch.ffi()
    pdata = aes_dec(patch_session, patch.data) if enc == 1 else patch.data
    if is_off:
        img[it_off:it_off + is_size] = bytes(img[is_off:is_off + is_size])
    tgt = it_off + is_size
    if tgt < old_image_size:
        img[tgt:old_image_size] = bytes(old_image_size - tgt)
    bsize = struct.unpack_from('>I', patch.hdr, o + 12)[0]
    bhash = bytes(patch.hdr[o + 16:o + 36])
    p = 0
    nblk = 0
    while bsize:
        blk = pdata[p:p + bsize]
        if hashlib.sha1(blk).digest() != bhash:
            raise ValueError('patch block hash mismatch')
        nsize = struct.unpack_from('>I', blk, 0)[0]
        nhash = blk[4:24]
        lzxdelta_apply(None, blk, 24, bsize, window, img)
        p += bsize
        nblk += 1
        bsize, bhash = nsize, nhash
    del img[new_image_size:]
    facts.update(old_image_size=old_image_size, new_image_size=new_image_size, blocks=nblk)
    return facts


def write_plain_xex(x, img, path):
    """Same header, file format info rewritten in place to: no encryption, basic, 1 block."""
    hdr = bytearray(x.hdr)
    o, info_size, enc, comp = x.ffi()
    if info_size < 16:
        raise ValueError('file format info too small')
    struct.pack_into('>IHHII', hdr, o, 16, 0, 1, len(img), 0)
    hdr[o + 16:o + info_size] = bytes(info_size - 16)
    with open(path, 'wb') as f:
        f.write(hdr)
        f.write(img)


def ver(v):
    return '%d.%d.%d.%d' % (v >> 28, (v >> 24) & 15, (v >> 8) & 0xFFFF, v & 0xFF)


def main(argv):
    if len(argv) < 3 or argv[0] != 'image':
        print(__doc__)
        return 2
    xex_path, out_path = argv[1], argv[2]
    patch_path = argv[argv.index('--patch') + 1] if '--patch' in argv else None
    xex_out = argv[argv.index('--xex') + 1] if '--xex' in argv else None
    x = Xex(xex_path)
    ei = x.exec_info()
    print('base: load %08X size %X media %08X ver %s title %08X' % (
        x.load_address(), x.image_size(), ei[0], ver(ei[1]), ei[3]))
    img = x.load_image()
    if patch_path:
        p = Xex(patch_path)
        pe = p.exec_info()
        keys = [struct.unpack_from('>I', p.hdr, 0x18 + i * 8)[0] for i in range(struct.unpack_from('>I', p.hdr, 0x14)[0])]
        print('patch: flags %X opt headers %s' % (p.flags, ' '.join('%X' % k for k in keys)))
        if pe:
            print('patch exec: media %08X ver %s base_ver %s title %08X' % (pe[0], ver(pe[1]), ver(pe[2]), pe[3]))
        facts = apply_patch(x, img, p)
        ei = x.exec_info()
        print('applied: digest_ok %s %s -> %s, image %X -> %X, %d blocks; new exec ver %s' % (
            facts['digest_ok'], ver(facts['src_ver']), ver(facts['tgt_ver']),
            facts['old_image_size'], facts['new_image_size'], facts['blocks'], ver(ei[1])))
    open(out_path, 'wb').write(img)
    print('wrote %s (%d bytes)' % (out_path, len(img)))
    if xex_out:
        write_plain_xex(x, img, xex_out)
        print('wrote %s' % xex_out)
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
