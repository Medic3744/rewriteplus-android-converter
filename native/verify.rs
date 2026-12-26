#[path = "apk_fs.rs"] mod apk_fs;
use std::{io::{Read,Seek,SeekFrom,BufRead},fs,path::Path};
fn main() -> std::io::Result<()> {
    let mut total=0;
    let mut count=0;
    for line in std::io::stdin().lock().lines() {
        let line=line?;
        let (marker,original)=line.split_once('\t').unwrap();
        let mut f=apk_fs::File::open(marker)?;
        let len=fs::metadata(original)?.len();
        assert_eq!(f.metadata()?.len(),len);
        assert_eq!(apk_fs::metadata(marker)?.len(),len);
        let mut reference=fs::File::open(original)?;
        let mut a=vec![0;131072];
        let mut b=a.clone();
        let mut pos=0;
        while pos<len {
            let n=std::cmp::min(len-pos,a.len() as u64) as usize;
            f.read_exact(&mut a[..n])?;
            reference.read_exact(&mut b[..n])?;
            assert_eq!(a[..n],b[..n],"{}",original);
            pos+=n as u64;
        }
        assert_eq!(f.read(&mut a)?,0);
        for at in [len.saturating_sub(37),len/2,0] {
            assert_eq!(f.seek(SeekFrom::End(at as i64-len as i64))?,at);
            assert_eq!(f.stream_position()?,at);
            reference.seek(SeekFrom::Start(at))?;
            let n=(len-at).min(47) as usize;
            assert_eq!(f.read(&mut a[..47])?,n);
            reference.read_exact(&mut b[..n])?;
            assert!(a[..n]==b[..n],"{}",original);
        }
        assert!(f.seek(SeekFrom::Start(0)).is_ok());
        assert!(f.seek(SeekFrom::Current(-1)).is_err());
        if len<256000 {assert!(apk_fs::read(Path::new(marker))?==fs::read(original)?);}
        count+=1; total+=len;
    }
    println!("{} files verified, {} bytes. EOF and seeks passed.",count,total);
    Ok(())
}
