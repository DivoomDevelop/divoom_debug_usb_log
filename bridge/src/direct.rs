//! Read-only CherryADB transport, using WinUSB or IOKit through nusb.
use crate::{valid_model, Result};
use nusb::{DeviceInfo, Endpoint, MaybeFuture, transfer::{Bulk, In, Out}};
use std::{io::Write, time::{Duration, Instant}, sync::atomic::{AtomicBool, Ordering}};

const TIMEOUT: Duration = Duration::from_secs(3);
const MAX: usize = 4096;
const LOCAL: u32 = 1;

pub struct Board {
    pub id: u64,
    pub model: String,
    pub serial: String,
    device: DeviceInfo,
}

// Transport identity is scoped to a USB connection; never use the serial for selection.
fn route(d: &DeviceInfo) -> u64 {
    let mut h = 2166136261u32;
    for b in d.bus_id().bytes().chain(d.port_chain().iter().copied()).chain([d.device_address()]) {
        h = (h ^ u32::from(b)).wrapping_mul(16777619);
    }
    (1u64 << 32) | u64::from(h)
}

pub fn boards() -> Result<Vec<Board>> {
    let mut found = Vec::new();
    for d in nusb::list_devices().wait()? {
        if !d.interfaces().any(|i| (i.class(), i.subclass(), i.protocol()) == (255, 66, 1)) {
            continue;
        }
        let Ok(Some(name)) = d.get_manufacturer_string().wait() else { continue };
        if !name.eq_ignore_ascii_case("Divoom") { continue; }
        let Ok(Some(model)) = d.get_product_string().wait() else { continue };
        if !valid_model(&model) { continue; }
        let serial = d.serial_number().filter(|s| !s.is_empty() && s.bytes().all(|b| b.is_ascii_graphic())).unwrap_or("-").to_owned();
        found.push(Board { id: route(&d), serial, model, device: d });
    }
    Ok(found)
}

struct Wire {
    input: Endpoint<Bulk, In>,
    output: Endpoint<Bulk, Out>,
}

fn checksum(b: &[u8]) -> u32 { b.iter().map(|&x| u32::from(x)).sum() }

fn header(command: &[u8; 4], a: u32, b: u32, data: &[u8]) -> Vec<u8> {
    let c = u32::from_le_bytes(*command);
    [c, a, b, data.len() as u32, checksum(data), !c].iter()
        .flat_map(|v| v.to_le_bytes()).collect()
}

struct Packet {
    cmd: [u8; 4],
    a: u32,
    b: u32,
    data: Vec<u8>,
}

impl Wire {
    fn open(board: &Board) -> Result<Self> {
        let device = board.device.open().wait()?;
        let config = device.active_configuration()?;
        let alt = config.interface_alt_settings()
            .find(|i| (i.class(), i.subclass(), i.protocol()) == (255, 66, 1))
            .ok_or("ADB interface unavailable")?;
        let interface = device.claim_interface(alt.interface_number()).wait()?;
        let addr = |dir| alt.endpoints().find(|e| e.address() & 0x80 == dir)
            .map(|e| e.address()).ok_or("missing bulk pipe");
        Ok(Self {
            input: interface.endpoint::<Bulk, In>(addr(0x80)?)?,
            output: interface.endpoint::<Bulk, Out>(addr(0)?)?,
        })
    }

    fn send(&mut self, command: &[u8; 4], a: u32, b: u32, data: &[u8]) -> Result<()> {
        // CherryADB expects a separate transfer for the header and payload.
        for bytes in [header(command, a, b, data).as_slice(), data] {
            if bytes.is_empty() { continue; }
            let r = self.output.transfer_blocking(bytes.to_vec().into(), TIMEOUT);
            r.status?;
            if r.actual_len != bytes.len() { return Err("short USB write".into()); }
        }
        Ok(())
    }

    fn read(&mut self, length: usize, idle: bool, stop: &AtomicBool) -> Result<Vec<u8>> {
        let mps = self.input.max_packet_size();
        let buf = self.input.allocate(length.div_ceil(mps) * mps);
        self.input.submit(buf);
        let start = Instant::now();
        loop {
            if let Some(c) = self.input.wait_next_complete(Duration::from_millis(100)) {
                c.status?;
                if c.actual_len != length { return Err("short USB read".into()); }
                return Ok(c.buffer[..length].to_vec());
            }
            if stop.load(Ordering::Relaxed) || (!idle && start.elapsed() > TIMEOUT) {
                self.input.cancel_all();
                return Err("USB read ended".into());
            }
        }
    }

    fn packet(&mut self, idle: bool, stop: &AtomicBool) -> Result<Packet> {
        let h = self.read(24, idle, stop)?;
        let word = |off: usize| u32::from_le_bytes(h[off..off+4].try_into().unwrap());
        let len = word(12) as usize;
        if word(20) != !word(0) || len > MAX { return Err("invalid ADB header".into()); }
        let data = if len == 0 { Vec::new() } else { self.read(len, false, stop)? };
        if checksum(&data) != word(16) { return Err("ADB checksum mismatch".into()); }
        Ok(Packet { cmd: h[..4].try_into().unwrap(), a: word(4), b: word(8), data })
    }
}

fn accepts(banner: &[u8], model: &str) -> bool {
    let Ok(s) = std::str::from_utf8(banner) else {return false};
    let Some(props) = s.trim_end_matches('\0').strip_prefix("device::") else { return false };
    let prop = |key: &str| props.split(';').find_map(|p| p.strip_prefix(key));
    prop("ro.product.name=") == Some("Divoom") &&
        prop("ro.product.model=") == Some(model) &&
        prop("ro.product.device=") == Some("divoom_log_v1")
}

pub fn stream(id: u64, stop: &AtomicBool) -> Result<()> {
    let list = boards()?;
    let mut matching = list.iter().filter(|b| b.id == id);
    let board = matching.next().ok_or("device disconnected")?;
    if matching.next().is_some() { return Err("ambiguous USB location".into()); }
    let mut link = Wire::open(board)?;
    link.send(b"CNXN", 0x01000000, MAX as u32, b"host::\0")?;
    let banner = link.packet(false, stop)?;
    if &banner.cmd != b"CNXN" || !accepts(&banner.data, &board.model) {
        return Err("device does not advertise Divoom USB Log v1".into());
    }

    link.send(b"OPEN", LOCAL, 0, b"shell:divoom_log\0")?;
    let ack = link.packet(false, stop)?;
    if &ack.cmd != b"OKAY" || ack.a == 0 || ack.b != LOCAL { return Err("stream unavailable".into()); }
    let remote = ack.a;
    let mut stdout = std::io::stdout().lock();
    let result = (|| -> Result<()> {
        let mut ready = false;
        while !stop.load(Ordering::Relaxed) {
            let p = link.packet(ready, stop)?;
            if &p.cmd == b"CLSE" { break; }
            if &p.cmd != b"WRTE" || p.a != remote || p.b != LOCAL {
                return Err("unexpected ADB packet".into());
            }
            stdout.write_all(&p.data)?;
            stdout.flush()?;
            link.send(b"OKAY", LOCAL, remote, &[])?;
            ready = true;
        }
        Ok(())
    })();
    let _ = link.send(b"CLSE", LOCAL, remote, &[]);
    if stop.load(Ordering::Relaxed) { Ok(()) } else { result }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn identity_is_protocol_based() {
        for m in ["Pixoo64", "TimesGate", "TimesCube", "Future_Model"] {
            let s = format!("device::ro.product.name=Divoom;ro.product.model={m};ro.product.device=divoom_log_v1");
            assert!(accepts(s.as_bytes(), m));
            assert!(!accepts(s.replace("_v1","_v2").as_bytes(),m));
            assert!(!accepts(s.replace("Divoom","Other").as_bytes(),m));
            assert!(!accepts(s.as_bytes(),"Different"));
        }
    }
    #[test]
    fn open_packet() {
        let msg = b"shell:divoom_log\0";
        let h = header(b"OPEN", 1, 0, msg);
        assert_eq!(h.len(), 24);
        assert_eq!(&h[..4], b"OPEN");
        assert_eq!(h[12], msg.len() as u8);
        assert_eq!(h[20], !b'O');
    }
}
