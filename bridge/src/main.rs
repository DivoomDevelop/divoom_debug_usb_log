//! Divoom log-only ADB client. No daemon, arbitrary command, or file transfer.
mod direct;
use std::{io::{self, Read, Write}, net::{TcpStream, SocketAddr}, time::Duration,
    sync::{Arc, atomic::{AtomicBool, Ordering}}};
type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

fn valid_model(model: &str) -> bool {
    !model.is_empty() && model.len() <= 64 &&
        model.bytes().all(|v| v.is_ascii_alphanumeric() || v == b'_')
}

fn service(s: &mut TcpStream, name: &str) -> Result<()> {
    s.write_all(format!("{:04x}{name}", name.len()).as_bytes())?;
    let mut status = [0u8; 4];
    s.read_exact(&mut status)?;
    if &status != b"OKAY" { return Err("ADB service unavailable".into()); }
    Ok(())
}

fn connect() -> io::Result<TcpStream> {
    let addr = SocketAddr::from(([127,0,0,1], 5037));
    let s = TcpStream::connect_timeout(&addr, Duration::from_millis(180))?;
    s.set_read_timeout(Some(Duration::from_secs(2)))?;
    s.set_write_timeout(Some(Duration::from_secs(2)))?;
    Ok(s)
}

fn supported(line: &str) -> Option<u32> {
    let f: Vec<_> = line.split_whitespace().collect();
    if f.get(1) != Some(&"device") || !f.contains(&"product:Divoom") ||
        !f.contains(&"device:divoom_log_v1") ||
        !f.iter().any(|s| s.strip_prefix("model:").is_some_and(valid_model)) {
        return None;
    }
    f.iter().find_map(|s| s.strip_prefix("transport_id:")?.parse().ok())
}

fn host_boards(mut s: TcpStream) -> Result<String> {
    service(&mut s, "host:devices-l")?;
    let mut size = [0u8;4];
    s.read_exact(&mut size)?;
    let mut data = vec![0; usize::from_str_radix(std::str::from_utf8(&size)?, 16)?];
    s.read_exact(&mut data)?;
    Ok(String::from_utf8(data)?)
}

fn host_stream(id: u32, stop: &AtomicBool) -> Result<()> {
    if !host_boards(connect()?)?.lines().any(|l| supported(l) == Some(id)) {
        return Err("device changed".into());
    }
    let mut s = connect()?;
    service(&mut s, &format!("host:transport-id:{id}"))?;
    service(&mut s, "shell:divoom_log")?;
    s.set_read_timeout(Some(Duration::from_millis(200)))?;
    let mut buf = [0;8192];
    let mut out = io::stdout().lock();
    while !stop.load(Ordering::Relaxed) {
        match s.read(&mut buf) {
            Ok(0) => break,
            Ok(n) => {out.write_all(&buf[..n])?;out.flush()?;}
            Err(e) if matches!(e.kind(),io::ErrorKind::WouldBlock|io::ErrorKind::TimedOut)=>continue,
            Err(e) => return Err(e.into())
        }
    }
    Ok(())
}

fn main() -> Result<()> {
    let a: Vec<_> = std::env::args().skip(1).collect();
    if a == ["devices", "-l"] {
        // If a local ADB daemon owns the interfaces, share it without changing its state.
        if let Ok(s) = connect() {
            for line in host_boards(s)?.lines().filter(|l| supported(l).is_some()) {
                println!("{line}");
            }
        } else {
            for b in direct::boards()? {
                println!("{} device product:Divoom model:{} device:divoom_log_v1 transport_id:{}", b.serial, b.model, b.id);
            }
        }
        return Ok(());
    }
    if a.len() != 5 || a[0] != "-t" || a[2..] != ["shell", "-n", "divoom_log"] {
        return Err("expected devices -l or -t ID shell -n divoom_log".into());
    }
    let id: u64 = a[1].parse()?;
    let stop = Arc::new(AtomicBool::new(false));
    let cancelled = stop.clone();
    std::thread::spawn(move || {
        let _ = io::stdin().read(&mut [0]);
        cancelled.store(true,Ordering::Relaxed);
    });
    match u32::try_from(id) {
        Ok(id) => host_stream(id,&stop),
        Err(_) => direct::stream(id,&stop)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn filter_before_open() {
        let row = "same device product:Divoom model:New_2 device:divoom_log_v1 transport_id:42";
        assert_eq!(supported(row),Some(42));
        assert_eq!(supported(&row.replace("same","???")),Some(42));
        assert_eq!(supported(&row.replace("42","43")),Some(43));
        for bad in [row.replace(" device "," offline "),row.replace("v1","v2"),row.replace("Divoom","Other")] {
            assert_eq!(supported(&bad),None);
        }
    }
}
