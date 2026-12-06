import struct, sys, json, collections, bisect
dump, regionsPath = sys.argv[1], sys.argv[2]
regions = sorted(json.load(open(regionsPath)), key=lambda r: r['address'])
starts = [r['address'] for r in regions]
def region(a):
    i = bisect.bisect_right(starts, a) - 1
    return regions[i] if i >= 0 and a < regions[i]['address'] + regions[i]['size'] else None
f = open(dump, 'rb'); h = f.read(32); _, _, _, ft, ncmds, size, _, _ = struct.unpack('<IiiIIIII', h)
cmds = f.read(size); off = 0
MB = 2**20; page = 4096; zero = bytes(page)
agg = collections.defaultdict(lambda: [0, 0])
missing = 0
for i in range(ncmds):
    cmd, cl = struct.unpack_from('<II', cmds, off)
    if cmd == 0x19:
        va, vs, fo, fs, maxp, initp = struct.unpack_from('<QQQQii', cmds, off + 24)
        r = region(va)
        key = (initp, r['tag'] if r else None, r['share'] if r else None, (r['flags'] & 1) if r else None)
        if r is None: missing += vs
        f.seek(fo); nonzero = 0; left = fs
        while left > 0:
            chunk = f.read(min(left, 1 << 20)); left -= len(chunk)
            if not chunk: break
            for p in range(0, len(chunk), page):
                if chunk[p:p + page] != zero[:len(chunk) - p if len(chunk) - p < page else page]: nonzero += min(page, len(chunk) - p)
        a = agg[key]; a[0] += vs; a[1] += nonzero
    off += cl
print("dump segments by (prot, tag, share_mode, submap): vm MB, non-zero MB")
for k, a in sorted(agg.items(), key=lambda x: -x[1][0]):
    if a[0] >= MB / 4: print(f"  {k}: {a[0]/MB:.1f} {a[1]/MB:.1f}")
print(f"segments outside any live region: {missing/MB:.1f}MB")
print(f"total rw: vm={sum(a[0] for k,a in agg.items() if k[0]&2)/MB:.1f} nonzero={sum(a[1] for k,a in agg.items() if k[0]&2)/MB:.1f}")
