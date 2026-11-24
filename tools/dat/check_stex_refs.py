import os,json,struct,sys,collections
root=sys.argv[1]; stex=set(os.listdir(os.path.join(root,'stex')))
miss=collections.Counter(); files=0; bad=0; refs=0
for d,_,fs in os.walk(root):
    for f in fs:
        if not f.endswith('.glb'): continue
        try:
            b=open(os.path.join(d,f),'rb').read(); n=struct.unpack_from('<I',b,12)[0]; j=json.loads(b[20:20+n])
        except Exception: bad+=1; continue
        files+=1
        for m in j.get('materials',[]):
            nm=m.get('name','')
            if nm.startswith('stex/'):
                refs+=1; t=nm[5:].split(';')[0]
                if t not in stex: miss[os.path.relpath(d,root).split(os.sep)[0]]+=1
print(root,'glb',files,'unreadable',bad,'stex refs',refs,'missing',sum(miss.values()),miss.most_common(8))
