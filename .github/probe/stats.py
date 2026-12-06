import struct, sys, collections
def macho(path):
    f=open(path,'rb'); h=f.read(32); magic,cpu,sub,ft,ncmds,size,flags,res=struct.unpack('<IiiIIIII',h)
    cmds=f.read(size); off=0; agg=collections.Counter(); cnt=collections.Counter(); big=[]
    for i in range(ncmds):
        cmd,cl=struct.unpack_from('<II',cmds,off)
        if cmd==0x19:
            name=cmds[off+8:off+24].rstrip(b'\0').decode(errors='replace')
            va,vs,fo,fs,maxp,initp=struct.unpack_from('<QQQQii',cmds,off+24)
            k=(initp,maxp); agg[(k,'vm')]+=vs; agg[(k,'file')]+=fs; cnt[k]+=1
            big.append((vs,fs,hex(va),initp,maxp,name))
        off+=cl
    MB=2**20
    for k in sorted(cnt): print(f"  prot init/max={k} segs={cnt[k]} vm={agg[(k,'vm')]/MB:.1f}MB file={agg[(k,'file')]/MB:.1f}MB")
    big.sort(reverse=True)
    for b in big[:12]: print(f"  big vm={b[0]/MB:.1f} file={b[1]/MB:.1f} at {b[2]} prot={b[3]}/{b[4]} {b[5]}")
def minidump(path):
    f=open(path,'rb'); d=f.read()
    sig,ver,n,rva=struct.unpack_from('<IIII',d,0)
    MB=2**20
    for i in range(n):
        t,sz,r=struct.unpack_from('<III',d,rva+12*i)
        if t==16:
            hs,es,c=struct.unpack_from('<IIQ',d,r)
            agg=collections.Counter()
            for j in range(c):
                base,ab,ap,_,rs,st,pr,ty,_=struct.unpack_from('<QQIIQIIII',d,r+hs+j*es)
                if st==0x1000: agg[(hex(ty),hex(pr))]+=rs
            for k,v in sorted(agg.items(), key=lambda x:-x[1]): print(f"  commit type={k[0]} protect={k[1]} {v/MB:.2f}MB")
        if t==22:
            print("  vmcounters", d[r:r+sz].hex())
for p in sys.argv[1:]:
    print("==",p)
    m=open(p,'rb').read(4)
    if m==b'MDMP': minidump(p)
    else: macho(p)
