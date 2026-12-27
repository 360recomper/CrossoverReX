"""Xbox 360 STFS (LIVE/CON/PIRS) package reader.

  python -I stfs_unpack.py info <package>
  python -I stfs_unpack.py list <package>
  python -I stfs_unpack.py unpack <package> <out_dir>

Read-only on the package. Follows the hash-table block chain, so fragmented files work too.
"""
import os
import struct
import sys

BLOCK = 0x1000
PER_TABLE = 0xAA  # hash records per hash block


def u24le(b, o):
    return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16)


def u24be(b, o):
    return (b[o] << 16) | (b[o + 1] << 8) | b[o + 2]


class Stfs:
    def __init__(self, path):
        self.f = open(path, 'rb')
        h = self.f.read(0x1000)
        self.magic = h[:4]
        if self.magic not in (b'LIVE', b'CON ', b'PIRS'):
            raise ValueError('not an STFS package: %r' % self.magic)
        self.header_size = struct.unpack('>I', h[0x340:0x344])[0]
        self.content_type = struct.unpack('>I', h[0x344:0x348])[0]
        self.title_id = struct.unpack('>I', h[0x360:0x364])[0]
        vd = h[0x379:0x379 + 0x24]
        self.block_sep = vd[2]
        self.ft_count = struct.unpack('<H', vd[3:5])[0]
        self.ft_block = u24le(vd, 5)
        self.total_blocks = struct.unpack('>I', vd[0x1C:0x20])[0]
        self.name = h[0x411:0x411 + 0x80].decode('utf-16-be', 'replace').split('\0')[0]
        # read-only packages (bit 0) keep one hash table per level, read-write ones keep two
        self.shift = 0 if (self.block_sep & 1) else 1
        self.base = (self.header_size + 0xFFF) & ~0xFFF

    def fix(self, b):
        """Data block number -> physical block index (counting hash blocks)."""
        n = (((b + PER_TABLE) // PER_TABLE) << self.shift) + b
        if b < PER_TABLE:
            return n
        n += ((b + PER_TABLE ** 2) // PER_TABLE ** 2) << self.shift
        if b < PER_TABLE ** 2:
            return n
        return n + (1 << self.shift)

    def block_off(self, b):
        return self.base + (self.fix(b) << 12)

    def hash_off(self, b):
        """Offset of the level-0 hash record for data block b."""
        step0 = 0xAB if self.shift == 0 else 0xAC
        tb = (b // PER_TABLE) * step0
        if b >= PER_TABLE:
            tb += ((b // PER_TABLE ** 2) + 1) << self.shift
        if b >= PER_TABLE ** 2:
            tb += 1 << self.shift
        return self.base + (tb << 12) + (b % PER_TABLE) * 0x18

    def read_block(self, b):
        self.f.seek(self.block_off(b))
        return self.f.read(BLOCK)

    def next_block(self, b):
        self.f.seek(self.hash_off(b) + 0x14)
        r = self.f.read(4)
        return u24be(r, 1)

    def chain(self, start, count, contiguous):
        b = start
        for i in range(count):
            yield b
            b = b + 1 if contiguous else self.next_block(b)

    def entries(self):
        raw = b''.join(self.read_block(b) for b in self.chain(self.ft_block, self.ft_count, False))
        out = []
        for i in range(0, len(raw), 0x40):
            e = raw[i:i + 0x40]
            flags = e[0x28]
            nlen = flags & 0x3F
            if nlen == 0:
                break
            out.append(dict(
                idx=len(out), name=e[:nlen].decode('latin-1'), dir=bool(flags & 0x80),
                contig=bool(flags & 0x40), blocks=u24le(e, 0x29), start=u24le(e, 0x2F),
                parent=struct.unpack('>h', e[0x32:0x34])[0], size=struct.unpack('>I', e[0x34:0x38])[0]))
        return out

    def paths(self):
        ents = self.entries()

        def full(e):
            parts = [e['name']]
            p = e['parent']
            while p != -1 and 0 <= p < len(ents):
                parts.append(ents[p]['name'])
                p = ents[p]['parent']
            return '/'.join(reversed(parts))
        for e in ents:
            e['path'] = full(e)
        return ents

    def read_file(self, e):
        left = e['size']
        out = bytearray()
        for b in self.chain(e['start'], e['blocks'], e['contig']):
            d = self.read_block(b)
            out += d[:min(BLOCK, left)]
            left -= BLOCK
            if left <= 0:
                break
        return bytes(out)


def main():
    sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    cmd, pkg = sys.argv[1], sys.argv[2]
    s = Stfs(pkg)
    if cmd == 'info':
        print('%s "%s" title %08X type %08X header 0x%X sep %d ft %d@%d blocks %d' % (
            s.magic.decode(), s.name, s.title_id, s.content_type, s.header_size, s.block_sep,
            s.ft_count, s.ft_block, s.total_blocks))
    elif cmd == 'list':
        for e in s.paths():
            print('%s %10d %s' % ('D' if e['dir'] else ' ', e['size'], e['path']))
    elif cmd == 'unpack':
        out = sys.argv[3]
        n = 0
        for e in s.paths():
            dst = os.path.join(out, *e['path'].split('/'))
            if e['dir']:
                os.makedirs(dst, exist_ok=True)
                continue
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with open(dst, 'wb') as f:
                f.write(s.read_file(e))
            n += 1
        print('unpacked %d files to %s' % (n, out))


if __name__ == '__main__':
    main()
