# hr.py <dump to change in place> <out counts> plus <mini> <seed> <percent>: the pages that the minidump lacks are gone, but for a percentage
# hr.py <dump> - minus <chunk> <seed> <percent>: a percentage of the chunks is gone; the stacks stay
# The first call keeps the header beside the dump, so that each later call starts from the whole file again.
import sys,struct,os,random,bisect
path=sys.argv[1]; mode=sys.argv[3]
keep=path+'.head'
f=open(path,'r+b')
if not os.path.exists(keep):
    f.seek(0); h=f.read(64); f.seek(0,2); open(keep,'wb').write(h+struct.pack('<Q',f.tell()))
b=open(keep,'rb').read(); head=bytearray(b[:64]); size=struct.unpack('<Q',b[64:])[0]; f.truncate(size)
def table(g,h):
    off,=struct.unpack_from('<Q',h,32); n,=struct.unpack_from('<H',h,56); g.seek(off); d=g.read(56*n)
    return [d[i*56:i*56+56] for i in range(n)]
def load(e): t,=struct.unpack_from('<I',e,0); return t==1
def span(e): o,v,p,fs,ms=struct.unpack_from('<QQQQQ',e,8); return o,v,fs
es=table(f,head)
stacks=[]; files=[]
for e in es:
    t,=struct.unpack_from('<I',e,0)
    if t!=4: continue
    o,_,_=span(e); fs,=struct.unpack_from('<Q',e,32); f.seek(o); d=f.read(fs); i=0
    while i+12<=len(d):
        ns,ds,ty=struct.unpack_from('<III',d,i); q=i+12+((ns+3)&~3)
        if ty==1 and ds>=336: stacks.append(struct.unpack_from('<Q',d,q+112+19*8)[0])
        if ty==0x46494c45:
            c,pg=struct.unpack_from('<QQ',d,q); names=d[q+16+24*c:q+ds].split(b'\0')
            for j in range(c):
                x,y,_=struct.unpack_from('<QQQ',d,q+16+24*j)
                if b'.so' in names[j] or names[j].endswith(b'/dotnet'): files.append((x,y))
        i=q+((ds+3)&~3)
stacks.sort(); files.sort(); fs0=[x for x,_ in files]
def infile(a):
    # what lies between two parts of a library is its data without a file
    i=bisect.bisect_right(fs0,a)
    return i>0 and (a<files[i-1][1]+0x100000)
def onstack(a,b):
    i=bisect.bisect_right(stacks,b)
    return any(s-4096<b and a<s+0x40000 for s in stacks[max(0,i-3):i+1])
seed=int(sys.argv[5]); pc=float(sys.argv[6]); r=random.Random(seed)
if mode=='plus':
    m=open(sys.argv[4],'rb'); mh=m.read(64); have=set()
    for e in table(m,mh):
        if load(e):
            _,v,fs=span(e)
            for p in range(v>>12,(v+fs+4095)>>12): have.add(p)
    chunk=4096; f.seek(0)
    import mmap; mm=mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ); zero=bytes(4096)
    def gone(a):
        # a page of a library, of a stack or without content is never what a minidump has by chance and matters
        if (a>>12) in have: return False
        return infile(a) or onstack(a,a+4096) or a in empty or not chosen(a//block)
    empty=set()
    for e in es:
        if load(e):
            o,v,fs=span(e)
            for i in range(0,fs,4096):
                if mm[o+i:o+i+4096]==zero: empty.add(v+i)
    mm.close()
else:
    chunk=int(sys.argv[4]); gone=lambda a: r.random()*100<pc and not onstack(a,a+chunk) and not infile(a)
# ClrMD refuses a file with more than 10,000 parts: then the pages are chosen in larger blocks.
block=4096; picks={}
def chosen(b):
    if b not in picks: picks[b]=r.random()*100<pc
    return picks[b]
def parts():
    global out,n
    out=[]; n=0; picks.clear()
    for e in es:
        if not load(e): out.append(e); continue
        o,v,fs=span(e); start=None; a=v
        def put(x,y):
            q=bytearray(e); struct.pack_into('<Q',q,8,o+x-v); struct.pack_into('<Q',q,16,x); struct.pack_into('<Q',q,32,y-x); struct.pack_into('<Q',q,40,y-x); out.append(bytes(q))
        while a<v+fs:
            z=min((a//chunk+1)*chunk,v+fs)
            if gone(a):
                n+=1
                if start is not None: put(start,a); start=None
            elif start is None: start=a
            a=z
        if start is not None: put(start,v+fs)
parts()
while len(out)>=10000 and mode=='plus': block*=2; parts()
assert len(out)<10000,len(out)
f.seek(size); struct.pack_into('<Q',head,32,size); struct.pack_into('<H',head,56,len(out)); f.write(b''.join(out)); f.seek(0); f.write(head); f.close()
print('block',block,'entries',len(out),'of',len(es),'gone',n,'stacks',len(stacks),'files',len(files))
