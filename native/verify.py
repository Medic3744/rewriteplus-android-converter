import sys, pathlib, struct, zipfile, base64, subprocess, tempfile, hashlib
P=pathlib.Path
dest,source,exe=map(P,sys.argv[1:])
h=hashlib.sha256()
total=direct=0
with tempfile.TemporaryDirectory(dir=dest.parent) as temp:
 for split in sorted(dest.glob('split_payload*.apk')):
    with zipfile.ZipFile(split) as z,open(split,'rb') as stream:
        pack=next(e for e in z.infolist() if e.filename.endswith('.bin'))
        assert pack.compress_type==0
        stream.seek(pack.header_offset+26)
        pos=pack.header_offset+30+sum(struct.unpack('<HH',stream.read(4)))
        end=pos+pack.file_size
        files=[]
        for row in z.read('assets/rewrite/index.tsv').splitlines():
            n,name=row.split(b'\t')
            name=base64.b64decode(name).decode()
            orig=source/({'Scene.pck':'SceneEN.pck','Gameexe.dat':'GameexeEN.dat'}.get(name,name))
            n=int(n)
            assert orig.stat().st_size==n
            total+=n
            if orig.suffix.lower() in ('.g00','.ogg','.ovk','.nwa','.omv'):
                marker=P(temp)/(str(len(files))+orig.suffix)
                marker.write_bytes(b'RWAPK02\n'+struct.pack('>QQ',pos,n)+str(split.resolve()).encode())
                files.append(str(marker)+'\t'+str(orig)+'\n')
                direct+=n
            else:
                stream.seek(pos)
                assert stream.read(n)==orig.read_bytes()
            pos+=n
        assert pos==end
        print(split.name,flush=True)
        subprocess.run([exe.resolve()],input=''.join(files).encode(),check=True)
print('total',total,'direct',direct,'copied',total-direct)
