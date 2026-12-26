use std::io::{self, Read, Write};
use std::path::Path;
use tinyasr::{Models, Transcription};

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    if args.len() != 3 {
        return Err("Usage: winnotch-voice MODEL VAD LANGUAGE; stdin is 16 kHz mono PCM16LE".into());
    }
    let mut model = Models::load_file(Path::new(&args[0]), Path::new(&args[1]))?;
    model.set_threads(std::thread::available_parallelism().map_or(1, |n| n.get().min(4)));
    let language = args[2].to_str().ok_or("Invalid language")?;
    let mut recognition = Transcription::new(&model, language, 4)?;
    let mut input = io::stdin().lock();
    let mut output = io::stdout().lock();
    let mut buffer = [0u8; 16000];
    let mut samples = Vec::with_capacity(buffer.len() / 2);
    loop {
        let mut size = 0;
        while size < buffer.len() {
            let count = input.read(&mut buffer[size..])?;
            if count == 0 { break; }
            size += count;
        }
        if size % 2 != 0 { return Err("Incomplete PCM sample".into()); }
        if size == 0 { break; }
        samples.clear();
        samples.extend(buffer[..size].chunks_exact(2)
            .map(|pair| i16::from_le_bytes([pair[0], pair[1]]) as f32 / 32768.0));
        recognition.push(&samples);
        for phrase in recognition.by_ref() {
            write_phrase(&mut output, phrase)?;
        }
    }
    recognition.finish();
    for phrase in recognition {
        write_phrase(&mut output, phrase)?;
    }
    Ok(())
}

fn write_phrase(output: &mut impl Write, phrase: Vec<tinyasr::Word>) -> io::Result<()> {
    let text = phrase.iter().map(|word| word.text.as_str()).collect::<Vec<_>>().join(" ");
    let text = text.trim();
    if !text.is_empty() { writeln!(output, "{text}")?; }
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
