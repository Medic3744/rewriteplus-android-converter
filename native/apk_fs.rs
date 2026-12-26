// SPDX-License-Identifier: MPL-2.0
//! Read-only asset slices. Ordinary files and directories keep native semantics.
use std::{fs, io::{self, Read, Seek, SeekFrom}, path::Path};
pub use std::fs::read_dir;

#[derive(Debug)]
pub struct File { inner: fs::File, base: u64, len: u64, pos: u64 }
pub struct Metadata(fs::Metadata, u64);
impl Metadata {
    pub fn len(&self) -> u64 { self.1 }
}
impl std::ops::Deref for Metadata {
    type Target = fs::Metadata;
    fn deref(&self) -> &Self::Target { &self.0 }
}
fn invalid() -> io::Error { io::Error::new(io::ErrorKind::InvalidData,"Invalid APK asset range") }
fn candidate(p: &Path, n:u64) -> bool {
    (24..=4096).contains(&n) && matches!(p.extension().and_then(|s|s.to_str()).unwrap_or("").to_ascii_lowercase().as_str(),
        "g00"|"omv"|"ovk"|"ogg"|"nwa")
}
impl File {
    pub fn open(path:impl AsRef<Path>) -> io::Result<Self> {
        let path=path.as_ref();
        let mut inner=fs::File::open(path)?;
        let mut len=inner.metadata()?.len();
        let mut base=0;
        if candidate(path,len) {
            let mut magic=[0;8];
            inner.read_exact(&mut magic)?;
            if &magic==b"RWAPK02\n" {
                let mut buf=[0;8];
                inner.read_exact(&mut buf)?;
                base=u64::from_be_bytes(buf);
                inner.read_exact(&mut buf)?;
                len=u64::from_be_bytes(buf);
                let mut apk=String::new();
                inner.take(4073).read_to_string(&mut apk)?;
                if !Path::new(&apk).is_absolute() || !apk.ends_with(".apk") { return Err(invalid()); }
                inner=fs::File::open(apk)?;
                if base.checked_add(len).ok_or_else(invalid)? > inner.metadata()?.len() { return Err(invalid()); }
            }
            inner.seek(SeekFrom::Start(base))?;
        }
        Ok(Self{inner,base,len,pos:0})
    }
    pub fn metadata(&self) -> io::Result<Metadata> { Ok(Metadata(self.inner.metadata()?,self.len)) }
}
impl Read for File {
    fn read(&mut self, buf:&mut [u8])->io::Result<usize> {
        let max=self.len.saturating_sub(self.pos).min(buf.len() as u64) as usize;
        if max==0 {return Ok(0);}
        let n=self.inner.read(&mut buf[..max])?;
        self.pos+=n as u64;
        Ok(n)
    }
}
impl Seek for File {
    fn seek(&mut self, from:SeekFrom)->io::Result<u64> {
        let pos=match from {
            SeekFrom::Start(n)=>Some(n),
            SeekFrom::Current(n)=>self.pos.checked_add_signed(n),
            SeekFrom::End(n)=>self.len.checked_add_signed(n)
        }.ok_or_else(invalid)?;
        self.inner.seek(SeekFrom::Start(self.base.checked_add(pos).ok_or_else(invalid)?))?;
        self.pos=pos;
        Ok(pos)
    }
}
pub fn metadata(path:impl AsRef<Path>)->io::Result<Metadata> {
    let p=path.as_ref();
    let m=fs::metadata(p)?;
    let len=if m.is_file() && candidate(p,m.len()) { File::open(p)?.len } else {m.len()};
    Ok(Metadata(m,len))
}
pub fn read(path:impl AsRef<Path>)->io::Result<Vec<u8>> {
    let mut f=File::open(path)?;
    let mut bytes=Vec::with_capacity(f.len.try_into().map_err(|_|invalid())?);
    f.read_to_end(&mut bytes)?;
    Ok(bytes)
}
