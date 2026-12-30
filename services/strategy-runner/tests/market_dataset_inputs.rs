use quantdesk_strategy_runner::runtime::{market_datasets::{self, Binding, Input, Scope},source_provisioning_input::{read_source_input,write_market_source_input,write_source_input}};
use sha2::{Digest,Sha256};
fn sample()->Input{
    let data=b"x,y\n";
    let version="a".repeat(64);
    Input{binding:Binding{dataset_id:"md-xetr-de0007164600".into(),version:version.clone(),alias:"sap".into(),
        format:"csv".into(),content_ref:"md-xetr-de0007164600".into(),content_digest:format!("sha256:{:x}",Sha256::digest(data)),
        size_bytes:data.len(),schema_ref:"quantdesk-market-csv-v1".into(),provenance_ref:version},
        scope:Some(Scope{venue:"XETR".into(),isin:"DE0007164600".into(),from:"2026-12-28".into(),to:"2026-12-28".into(),
            completeness:"ProviderSnapshots".into(),trade_count:1}),
        csv_hex:Some("782c790a".into())}
}
#[test]
fn payload_and_recovery_metadata_are_distinct(){
    let mut input=sample();
    assert!(market_datasets::validate_inputs(&[input.clone()],true).is_ok());
    input.csv_hex=None;input.scope=None;
    assert!(market_datasets::validate_inputs(&[input.clone()],false).is_ok());
    assert!(market_datasets::validate_inputs(&[input],true).is_err());
}
#[test]
fn rejects_tampering_traversal_and_duplicates(){
    let mut input=sample();input.csv_hex=Some("782c780a".into());
    assert!(market_datasets::validate_inputs(&[input],true).is_err());
    let mut input=sample();input.binding.alias="../sap".into();
    assert!(market_datasets::validate_inputs(&[input],true).is_err());
    let input=sample();
    assert!(market_datasets::validate_inputs(&[input.clone(),input],true).is_err());
}
#[test]
fn legacy_frame_and_market_frame_roundtrip(){
    let mut frame=Vec::new();
    write_source_input(&mut frame,b"{}",b"zip").unwrap();
    assert_eq!(&frame[..8],b"QDSRC001");
    assert!(read_source_input(frame.as_slice()).unwrap().market().is_empty());
    frame.clear();
    let inputs=vec![sample()];
    write_market_source_input(&mut frame,b"{}",b"zip",&inputs).unwrap();
    assert_eq!(&frame[..8],b"QDSRC002");
    let decoded=read_source_input(frame.as_slice()).unwrap();
    assert_eq!(decoded.market(),inputs.as_slice());
    assert_eq!(decoded.archive(),b"zip");
    frame.push(0);
    assert!(read_source_input(frame.as_slice()).is_err());
}
#[cfg(target_os="linux")]
#[test]
fn staged_files_are_exact_and_verified(){
    use std::{fs,time::{SystemTime,UNIX_EPOCH},os::unix::fs::PermissionsExt};
    let dir=std::env::temp_dir().join(format!("qd-market-{}-{}",std::process::id(),SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos()));
    fs::create_dir(&dir).unwrap();
    let input=vec![sample()];
    market_datasets::materialize::stage(&dir,&input).unwrap();
    market_datasets::materialize::verify(&dir,&input).unwrap();
    let path=dir.join("datasets/sap.csv");
    assert_eq!(fs::metadata(&path).unwrap().permissions().mode()&0o777,0o444);
    fs::set_permissions(&path,fs::Permissions::from_mode(0o644)).unwrap();
    assert!(market_datasets::materialize::verify(&dir,&input).is_err());
    fs::remove_dir_all(dir).unwrap();
}
