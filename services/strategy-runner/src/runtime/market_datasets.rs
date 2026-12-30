//! Bounded, coordinator-authorized CSV data for the mvp-004 native policy.
//! No paths, URLs, credentials or commands are accepted from an assignment.
use serde::{Deserialize, Serialize};
use sha2::{Digest,Sha256};
use std::collections::BTreeSet;

pub const MAX_BYTES: usize = 2 * 1024 * 1024;
pub const MAX_COUNT: usize = 4;
pub const MAX_FRAME: usize = 2 * MAX_BYTES + 64 * 1024;

#[derive(Debug,Clone,PartialEq,Eq,Serialize,Deserialize)]
#[serde(rename_all="camelCase",deny_unknown_fields)]
pub struct Binding {
    pub dataset_id:String,pub version:String,pub alias:String,pub format:String,
    pub content_ref:String,pub content_digest:String,pub size_bytes:usize,pub schema_ref:String,pub provenance_ref:String,
}
#[derive(Debug,Clone,PartialEq,Eq,Serialize,Deserialize)]
#[serde(rename_all="camelCase",deny_unknown_fields)]
pub struct Scope {
    pub venue:String,pub isin:String,pub from:String,pub to:String,pub completeness:String,pub trade_count:u32,
}
#[derive(Debug,Clone,PartialEq,Eq,Serialize,Deserialize)]
#[serde(rename_all="camelCase",deny_unknown_fields)]
pub struct Input {
    pub binding:Binding,pub scope:Option<Scope>,pub csv_hex:Option<String>,
}
fn lower_hex(s:&str,n:usize)->bool{s.len()==n&&s.bytes().all(|c|c.is_ascii_digit()||(b'a'..=b'f').contains(&c))}
fn alias(s:&str)->bool{
    (1..=64).contains(&s.len())&&s.as_bytes()[0].is_ascii_lowercase()&&
        s.bytes().all(|c|c.is_ascii_lowercase()||c.is_ascii_digit()||c==b'_')
}
pub fn validate_bindings(bindings:&[Binding])->Result<(),String>{
    if !(1..=MAX_COUNT).contains(&bindings.len()){return Err("dataset count".into());}
    let mut aliases=BTreeSet::new();let mut sum=0usize;
    for b in bindings{
        if !alias(&b.alias)||!aliases.insert(&b.alias)||b.dataset_id.len()!=20||!b.dataset_id.starts_with("md-")||
            !b.dataset_id.bytes().all(|c|c.is_ascii_lowercase()||c.is_ascii_digit()||c==b'-')||
            !lower_hex(&b.version,64)||b.content_ref!=b.dataset_id||b.format!="csv"||
            !b.content_digest.strip_prefix("sha256:").is_some_and(|s|lower_hex(s,64))||
            b.size_bytes==0||b.size_bytes>MAX_BYTES||b.schema_ref!="quantdesk-market-csv-v1"||b.provenance_ref!=b.version {
            return Err("invalid market binding".into());
        }
        sum=sum.checked_add(b.size_bytes).ok_or("dataset size overflow")?;
    }
    if sum>MAX_BYTES{return Err("dataset bytes exceeded".into());}
    Ok(())
}
pub fn identity(bindings:&[Binding])->Result<String,String>{
    validate_bindings(bindings)?;
    Ok(format!("sha256:{:x}",Sha256::digest(serde_json::to_vec(bindings).map_err(|_|"binding encoding")?)))
}
fn date(s:&str)->bool{
    s.len()==10&&s.bytes().enumerate().all(|(i,c)|if i==4||i==7{c==b'-'}else{c.is_ascii_digit()})
}
pub fn bytes(input:&Input)->Result<Vec<u8>,String>{
    let b=&input.binding;
    let scope=input.scope.as_ref().ok_or("dataset scope missing")?;
    if !matches!(scope.venue.as_str(),"XETR"|"XEUR")||scope.isin.len()!=12||
        !scope.isin.bytes().all(|c|c.is_ascii_uppercase()||c.is_ascii_digit())||
        format!("md-{}-{}",scope.venue.to_ascii_lowercase(),scope.isin.to_ascii_lowercase())!=b.dataset_id||
        !date(&scope.from)||!date(&scope.to)||scope.from>scope.to||
        scope.trade_count==0||scope.trade_count>500_000||!matches!(scope.completeness.as_str(),"ProviderSnapshots"|"GapsOrPartial"){
        return Err("dataset scope invalid".into());
    }
    let hex=input.csv_hex.as_ref().ok_or("dataset bytes missing")?;
    if !lower_hex(hex,b.size_bytes.checked_mul(2).ok_or("dataset size")?){return Err("dataset encoding invalid".into());}
    let nibble=|c:u8|if c.is_ascii_digit(){c-b'0'}else{c-b'a'+10};
    let bytes: Vec<u8> = hex
    .as_bytes()
    .as_chunks::<2>()
    .0
    .iter()
    .map(|p| nibble(p[0]) * 16 + nibble(p[1]))
    .collect();
    if format!("sha256:{:x}",Sha256::digest(&bytes))!=b.content_digest{return Err("dataset digest differs".into());}
    Ok(bytes)
}
pub fn bindings(inputs:&[Input])->Vec<Binding>{inputs.iter().map(|i|i.binding.clone()).collect()}
pub fn validate_inputs(inputs:&[Input],require_bytes:bool)->Result<(),String>{
    validate_bindings(&bindings(inputs))?;
    for input in inputs {
        if require_bytes || input.csv_hex.is_some() || input.scope.is_some() {bytes(input)?;}
    }
    Ok(())
}

// The helper runs before untrusted code, inside an exclusively owned attempt volume.
// It writes only a sibling of the validated workspace. Both stage and verify helpers
// independently check content, uid/gid, permissions, links and exact file set.
#[cfg(target_os="linux")]
pub mod materialize {
    use super::*;
    use std::{fs::{self,DirBuilder,OpenOptions},io::{self,Write,Read},os::unix::fs::{DirBuilderExt,MetadataExt,OpenOptionsExt,PermissionsExt},path::Path};
    fn invalid(_:impl std::fmt::Display)->io::Error{io::Error::new(io::ErrorKind::InvalidData,"Invalid market dataset input")}
    fn manifest(inputs:&[Input])->io::Result<Vec<u8>>{
        let values:Vec<_>=inputs.iter().map(|i|serde_json::json!({"binding":i.binding,"scope":i.scope})).collect();
        serde_json::to_vec(&serde_json::json!({"schemaVersion":1,"datasets":values})).map_err(invalid)
    }
    fn layout(inputs:&[Input])->io::Result<Vec<(String,Vec<u8>)>>{
        validate_inputs(inputs,true).map_err(invalid)?;
        let mut values=Vec::new();
        for i in inputs{values.push((format!("{}.csv",i.binding.alias),bytes(i).map_err(invalid)?));}
        values.push(("manifest.json".into(),manifest(inputs)?));
        Ok(values)
    }
    pub fn stage(attempt:&Path,inputs:&[Input])->io::Result<()>{
        let values=layout(inputs)?;
        let dir=attempt.join("datasets");
        DirBuilder::new().mode(0o755).create(&dir)?;
        for (name,data) in values {
            let mut file=OpenOptions::new().write(true).create_new(true).mode(0o444).open(dir.join(name))?;
            file.write_all(&data)?; file.sync_all()?;
            file.set_permissions(fs::Permissions::from_mode(0o444))?;
        }
        verify(attempt,inputs)
    }
    pub fn verify(attempt:&Path,inputs:&[Input])->io::Result<()>{
        let values=layout(inputs)?;
        let dir=attempt.join("datasets");
        let parent=fs::symlink_metadata(attempt)?;
        let meta=fs::symlink_metadata(&dir)?;
        if !meta.is_dir()||meta.uid()!=parent.uid()||meta.gid()!=parent.gid()||meta.dev()!=parent.dev()||meta.mode()&0o777!=0o755{
            return Err(invalid("directory"));
        }
        let actual:BTreeSet<_>=fs::read_dir(&dir)?.map(|e|e.map(|e|e.file_name())).collect::<io::Result<_>>()?;
        let expected:BTreeSet<_>=values.iter().map(|(name,_)|std::ffi::OsString::from(name.as_str())).collect();
        if actual!=expected{return Err(invalid("unexpected dataset file"));}
        for (name,data) in values{
            let path=dir.join(name);
            let meta=fs::symlink_metadata(&path)?;
            if !meta.is_file()||meta.nlink()!=1||meta.uid()!=parent.uid()||meta.gid()!=parent.gid()||meta.dev()!=parent.dev()||
                meta.mode()&0o777!=0o444||meta.len()!=data.len() as u64{return Err(invalid("dataset file metadata"));}
            let file=OpenOptions::new().read(true).custom_flags(rustix::fs::OFlags::NOFOLLOW.bits() as i32).open(path)?;
            let mut actual=Vec::new();file.take(data.len() as u64+1).read_to_end(&mut actual)?;
            if actual!=data{return Err(invalid("dataset content"));}
        }
        Ok(())
    }
}
