# nofile.py <dump>: gives the program's assembly a name in the dump that no file has, as on a machine without the program
import mmap, sys

with open(sys.argv[1], 'r+b') as f:
    m = mmap.mmap(f.fileno(), 0)
    for enc in ('utf-16-le', 'utf-8'):
        for name in ('DumpMiner.CrashPrograms', 'DumpMiner.CrashPrograms.Debug'):
            old, new = (name + '.dll').encode(enc), (name + '.old').encode(enc)
            at = m.find(old)
            while at >= 0:
                m[at:at + len(old)] = new
                at = m.find(old, at + 1)
    m.close()
