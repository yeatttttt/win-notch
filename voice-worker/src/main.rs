use std::io::{self, Read, Write};
use std::path::Path;
use tinyasr::{Event, Models, Options, Session, Word};

fn read(input: &mut impl Read, samples: &mut Vec<f32>) -> io::Result<bool> {
    let mut buffer = [0u8; 6400]; // 200 ms, PCM16LE at 16 kHz.
    let mut size = 0;
    while size < buffer.len() {
        let n = input.read(&mut buffer[size..])?;
        if n == 0 { break; }
        size += n;
    }
    if size % 2 != 0 { return Err(io::Error::from(io::ErrorKind::UnexpectedEof)); }
    samples.extend(buffer[..size].chunks_exact(2)
        .map(|pair| i16::from_le_bytes([pair[0], pair[1]]) as f32 / 32768.0));
    Ok(size == buffer.len())
}

// Each Partial replaces only the open sentence / unstable stream tail.
// Diagnostics are not partials and must never erase the last hypothesis.
#[derive(Default)]
struct Preview {
    committed: Vec<Word>,
    open: Vec<Word>,
    tail: Vec<Word>,
    last: (String, String, String),
    sequence: u64,
}

fn render(words: &[Word]) -> String {
    let mut text = String::new();
    for word in words {
        if !text.is_empty() && !word.join { text.push(' '); }
        text.push_str(&word.text.replace(['\n', '\r', '\t'], " "));
    }
    text.trim().to_owned()
}

impl Preview {
    fn emit(&mut self, events: Vec<Event>, done: bool, output: &mut impl Write) -> io::Result<()> {
        for event in events {
            match event {
                Event::Commit(words) => {
                    // A commit can arrive before another Partial. Remove the
                    // now committed time range from the OLD hypothesis only.
                    if let Some(last) = words.last() {
                        self.open.retain(|word| word.start >= last.end - 0.001);
                        self.tail.retain(|word| word.start >= last.end - 0.001);
                    }
                    self.committed.extend(words);
                }
                Event::Replace(words) => {
                    self.committed = words;
                    self.open.clear();
                    self.tail.clear();
                }
                Event::Partial { open, tail } => { self.open = open; self.tail = tail; }
                Event::Eou { .. } => {}
            }
        }
        if done { self.open.clear(); self.tail.clear(); }
        let next = (render(&self.committed), render(&self.open), render(&self.tail));
        if done || next != self.last {
            self.sequence += 1;
            writeln!(output, "{}\t{}\t{}\t{}\t{}",
                if done { "F" } else { "P" }, self.sequence, next.0, next.1, next.2)?;
            output.flush()?;
            self.last = next;
        }
        Ok(())
    }
}

fn ready(output: &mut impl Write) -> io::Result<()> {
    writeln!(output, "READY")?;
    output.flush()
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if args.len() != 3 { return Err("Expected MODEL VAD LANGUAGE_OR_LID".into()); }
    let mut model = Models::load_file(Path::new(&args[0]), Path::new(&args[1]))?;
    let threads = std::thread::available_parallelism().map_or(1, |n| n.get().min(4));
    model.set_threads(threads);
    let mut input = io::stdin().lock();
    let mut output = io::stdout().lock();
    let mut preview = Preview::default();
    let mut samples = Vec::new();
    let language = match args[2].to_str() {
        Some(code @ ("en" | "ru" | "uk")) => {
            ready(&mut output)?;
            code.to_owned()
        }
        _ => {
            let mut lid = tinyasr::lid::Model::from_file(&args[2])?;
            lid.set_threads(threads);
            lid.set_vad(&std::fs::read(&args[1])?)?;
            // ASR, VAD and LID are all loaded BEFORE the UI may start capture.
            ready(&mut output)?;
            loop {
                let more = read(&mut input, &mut samples)?;
                if more && (samples.len() < 38400 || samples.len() % 9600 != 0) { continue; }
                let speech = lid.speech(&samples).unwrap_or_default();
                if !more || speech.len() >= 20800 {
                    if samples.is_empty() || speech.is_empty() {
                        preview.emit(Vec::new(), true, &mut output)?;
                        return Ok(());
                    }
                    break lid.detect(&samples, &["en", "ru", "uk"]).map(|v| v.0)
                        .unwrap_or_else(|| "ru".into());
                }
                if samples.len() >= 96000 && speech.is_empty() { samples.drain(..76800); }
            }
        }
    };
    let start = std::time::Instant::now();
    let options = Options {
        low_cpu: true,
        clock: Some(Box::new(move || start.elapsed().as_secs_f64())),
        ..Default::default()
    };
    let mut session = Session::new(&model, &language, options)?;
    if !samples.is_empty() { preview.emit(session.push(&samples), false, &mut output)?; }
    loop {
        samples.clear();
        let more = read(&mut input, &mut samples)?;
        if !samples.is_empty() { preview.emit(session.push(&samples), false, &mut output)?; }
        if !more { break; }
    }
    preview.emit(session.finish(), true, &mut output)?;
    Ok(())
}

fn main() -> std::process::ExitCode {
    match run() {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(error) => {
            eprintln!("{error}");
            std::process::ExitCode::FAILURE
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn word(text: &str, start: f32, end: f32) -> Word {
        Word { text: text.into(), start, end, join: false }
    }

    #[test]
    fn snapshots_keep_tail_after_diagnostics_and_finalize_once() {
        let mut p = Preview::default();
        let mut out = Vec::new();
        ready(&mut out).unwrap();
        p.emit(vec![Event::Partial { open: vec![word("hello", 0.1, 0.4)],
            tail: vec![word("word", 0.5, 0.8)] }], false, &mut out).unwrap();
        let before = out.len();
        p.emit(vec![Event::Eou { at: 1.0, p: 0.2 }], false, &mut out).unwrap();
        assert_eq!(out.len(), before);
        p.emit(vec![Event::Commit(vec![word("hello", 0.1, 0.4)])], false, &mut out).unwrap();
        p.emit(vec![Event::Partial { open: vec![word("world", 0.5, 0.8)], tail: vec![] }],
            false, &mut out).unwrap();
        p.emit(vec![Event::Commit(vec![word("world.", 0.5, 0.8)])], true, &mut out).unwrap();
        assert_eq!(String::from_utf8(out).unwrap(),
            "READY\nP\t1\t\thello\tword\nP\t2\thello\t\tword\nP\t3\thello\tworld\t\nF\t4\thello world.\t\t\n");
    }

    #[test]
    fn no_speech_has_explicit_empty_final() {
        let mut out = Vec::new();
        Preview::default().emit(vec![], true, &mut out).unwrap();
        assert_eq!(String::from_utf8(out).unwrap(), "F\t1\t\t\t\n");
    }
}
