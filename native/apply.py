from pathlib import Path
import shutil,sys
root=Path(sys.argv[1])/'crates'
assets=root/'siglus_assets/src'
vm=root/'siglus_scene_vm/src'
shutil.copy(Path(__file__).with_name('apk_fs.rs'),assets)
p=assets/'lib.rs'
s=p.read_text()
if 'pub mod apk_fs;' not in s: p.write_text(s+'\n#[cfg(target_os="android")]\npub mod apk_fs;\n')
for d,names,alias in [(assets,['ogg_xor','nwa','omv','ovk'],'crate::apk_fs::File'),(vm,['resource','movie/mod'],'siglus_assets::apk_fs as fs')]:
    for name in names:
        p=d/(name+'.rs')
        s=p.read_text()
        if alias in s: continue
        visibility='pub(crate) ' if name=='resource' else ''
        original=visibility+'use std::fs'+('::File' if d==assets else '')+';'
        assert s.count(original)==1,p
        p.write_text(s.replace(original,'#[cfg(not(target_os="android"))]\n'+original+'\n#[cfg(all(target_os="android",not(any(feature="nfs",feature="smb"))))]\n'+visibility+'use '+alias+';'))
