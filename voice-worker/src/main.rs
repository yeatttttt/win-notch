use std::io::{self, Read, Write};
use std::path::Path;
use tinyasr::{Event, Models, Options, Session, Word};

fn read(input: &mut impl Read, samples: &mut Vec<f32>) -> io::Result<bool> {
    let mut buffer = [0u8; 6400];
    let mut size = 0;
    while size < buffer.len() {
        let n = input.read(&mut buffer[size..])?;
        if n == 0 {
            break;
        }
        size += n;
    }
    if size % 2 != 0 {
        return Err(io::Error::from(io::ErrorKind::UnexpectedEof));
    }
    samples.extend(
        buffer[..size]
            .chunks_exact(2)
            .map(|pair| i16::from_le_bytes([pair[0], pair[1]]) as f32 / 32768.0),
    );
    Ok(size == buffer.len())
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if args.len() != 3 {
        return Err("Expected MODEL VAD LANGUAGE_OR_LID".into());
    }
    let mut model = Models::load_file(Path::new(&args[0]), Path::new(&args[1]))?;
    let threads = std::thread::available_parallelism().map_or(1, |n| n.get().min(4));
    model.set_threads(threads);
    let mut input = io::stdin().lock();
    let mut output = io::stdout().lock();
    let mut samples = Vec::new();
    let language = match args[2].to_str() {
        Some(code @ ("en" | "ru" | "uk")) => code.to_owned(),
        _ => {
            let mut lid = tinyasr::lid::Model::from_file(&args[2])?;
            lid.set_threads(threads);
            lid.set_vad(&std::fs::read(&args[1])?)?;
            loop {
                let more = read(&mut input, &mut samples)?;
                if more && (samples.len() < 38400 || samples.len() % 9600 != 0) {
                    continue;
                }
                let speech = lid.speech(&samples).unwrap_or_default();
                if !more || speech.len() >= 20800 {
                    if samples.is_empty() {
                        return Ok(());
                    }
                    break lid
                        .detect(&samples, &["en", "ru", "uk"])
                        .map(|v| v.0)
                        .unwrap_or_else(|| "ru".into());
                }
                if samples.len() >= 96000 && speech.is_empty() {
                    samples.drain(..76800);
                }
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
    let mut committed: Vec<Word> = Vec::new();
    let mut last = String::new();
    // Every output line replaces the whole preview, including its unstable tail.
    let mut emit = |events: Vec<Event>, done: bool| -> io::Result<()> {
        if events.is_empty() && !done {
            return Ok(());
        }
        let mut partial = Vec::new();
        for event in events {
            match event {
                Event::Commit(words) => committed.extend(words),
                Event::Replace(words) => committed = words,
                Event::Partial { mut open, tail } => {
                    open.extend(tail);
                    partial = open;
                }
                Event::Eou { .. } => continue,
            }
        }
        if done {
            partial.clear();
        }
        let text = committed
            .iter()
            .chain(&partial)
            .map(|w| w.text.as_str())
            .collect::<Vec<_>>()
            .join(" ")
            .replace(['\n', '\r'], " ");
        if last != text || done {
            writeln!(output, "{}", text.trim())?;
            output.flush()?;
            last = text;
        }
        Ok(())
    };
    if !samples.is_empty() {
        emit(session.push(&samples), false)?;
    }
    loop {
        samples.clear();
        let more = read(&mut input, &mut samples)?;
        if !samples.is_empty() {
            emit(session.push(&samples), false)?;
        }
        if !more {
            break;
        }
    }
    emit(session.finish(), true)?;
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
