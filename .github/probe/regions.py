import ctypes, sys, json, collections
lib = ctypes.CDLL('/usr/lib/libproc.dylib')
U32, U64 = ctypes.c_uint32, ctypes.c_uint64
class RegionInfo(ctypes.Structure):
    _fields_ = [(n, U32) for n in ('prot', 'maxprot', 'inherit', 'flags')] + [('offset', U64)] + \
               [(n, U32) for n in ('behavior', 'wired', 'tag', 'resident', 'sharedNowPrivate', 'swapped', 'dirtied', 'ref', 'shadow', 'share', 'privateResident', 'sharedResident', 'objId', 'depth')] + \
               [('address', U64), ('size', U64)]
pid = int(sys.argv[1]); out = sys.argv[2]
regions = []; address = 0
info = RegionInfo()
while True:
    n = lib.proc_pidinfo(pid, 7, U64(address), ctypes.byref(info), ctypes.sizeof(info))
    if n <= 0: break
    regions.append({f: getattr(info, f) for f, _ in RegionInfo._fields_})
    nxt = info.address + info.size
    if nxt <= address: break
    address = nxt
json.dump(regions, open(out, 'w'))
MB = 2**20; page = 16384
agg = collections.defaultdict(lambda: [0, 0, 0, 0])
for r in regions:
    k = ('r' if r['prot'] & 1 else '-') + ('w' if r['prot'] & 2 else '-') + ('x' if r['prot'] & 4 else '-'), r['share'], 'submap' if r['flags'] & 1 else '', r['tag']
    a = agg[k]; a[0] += r['size']; a[1] += r['resident'] * page; a[2] += r['dirtied'] * page; a[3] += 1
print(f"regions={len(regions)} (prot, share_mode, submap, tag): virtual resident dirtied count")
for k, a in sorted(agg.items(), key=lambda x: -x[1][0]):
    if a[0] >= MB / 4: print(f"  {k}: {a[0]/MB:.1f} {a[1]/MB:.1f} {a[2]/MB:.1f} n={a[3]}")
acc = sum(r['size'] for r in regions if r['prot'] & 7 and r['share'] != 6)
accAll = sum(r['size'] for r in regions if r['prot'] & 7)
print(f"accessible not-empty={acc/MB:.1f}MB accessible all={accAll/MB:.1f}MB")
for r in sorted(regions, key=lambda r: -r['size'])[:25]:
    print(f"  {r['address']:#x} {r['size']/MB:.1f}MB prot={r['prot']}/{r['maxprot']} share={r['share']} flags={r['flags']} tag={r['tag']} res={r['resident']*page/MB:.2f} dirty={r['dirtied']*page/MB:.2f} depth={r['depth']}")
