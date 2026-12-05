//! Audio decode (symphonia: OGG Vorbis, MP3, WAV), windowed-sinc resampling and WAV encoding.
//!
//! symphonia is licensed MPL-2.0 (file-level copyleft): using it unmodified from this MIT crate is fine;
//! changes to symphonia's own files would have to be published under the MPL.

use std::io::Cursor;

use symphonia::core::codecs::audio::AudioDecoderOptions;
use symphonia::core::codecs::CodecParameters;
use symphonia::core::errors::Error;
use symphonia::core::formats::probe::Hint;
use symphonia::core::formats::{FormatOptions, TrackType};
use symphonia::core::io::{MediaSourceStream, MediaSourceStreamOptions};
use symphonia::core::meta::MetadataOptions;

use crate::Result;

/// Decodes the default audio track. Returns (channels, sample rate, interleaved f32 samples).
pub fn decode(bytes: Vec<u8>, ext: &str) -> Result<(u32, u32, Vec<f32>)> {
    let mss = MediaSourceStream::new(Box::new(Cursor::new(bytes)), MediaSourceStreamOptions::default());
    let mut hint = Hint::new();
    if !ext.is_empty() {
        hint.with_extension(ext.trim_start_matches('.'));
    }
    let mut format = symphonia::default::get_probe()
        .probe(&hint, mss, FormatOptions::default(), MetadataOptions::default())
        .map_err(|e| format!("unsupported or corrupt audio: {e}"))?;
    let track = format.default_track(TrackType::Audio).ok_or("no audio track")?;
    let track_id = track.id;
    let params = match &track.codec_params {
        Some(CodecParameters::Audio(p)) => p.clone(),
        _ => return Err("audio track has no codec parameters".into()),
    };
    let mut decoder = symphonia::default::get_codecs()
        .make_audio_decoder(&params, &AudioDecoderOptions::default())
        .map_err(|e| format!("no decoder for this codec: {e}"))?;

    let mut samples: Vec<f32> = Vec::new();
    let mut tmp: Vec<f32> = Vec::new();
    let mut channels = params.channels.as_ref().map(|c| c.count() as u32).unwrap_or(0);
    let mut rate = params.sample_rate.unwrap_or(0);
    loop {
        let packet = match format.next_packet() {
            Ok(Some(p)) => p,
            Ok(None) => break,
            Err(Error::IoError(e)) if e.kind() == std::io::ErrorKind::UnexpectedEof => break,
            Err(Error::ResetRequired) => break,
            Err(e) => return Err(format!("demux error: {e}")),
        };
        if packet.track_id != track_id {
            continue;
        }
        match decoder.decode(&packet) {
            Ok(buf) => {
                let spec = buf.spec();
                channels = spec.channels().count() as u32;
                rate = spec.rate();
                buf.copy_to_vec_interleaved(&mut tmp);
                samples.extend_from_slice(&tmp);
            }
            // A corrupt packet is skipped, like players do.
            Err(Error::DecodeError(_)) => continue,
            Err(e) => return Err(format!("decode error: {e}")),
        }
    }
    if channels == 0 || rate == 0 {
        return Err("could not determine channels / sample rate".into());
    }
    Ok((channels, rate, samples))
}

fn sinc(x: f64) -> f64 {
    if x.abs() < 1e-9 { 1.0 } else { (std::f64::consts::PI * x).sin() / (std::f64::consts::PI * x) }
}

/// Windowed-sinc (Blackman, 16 taps each side) resampler. Lowpasses when downsampling.
pub fn resample(src: &[f32], channels: usize, src_rate: u32, dst_rate: u32) -> Result<Vec<f32>> {
    if channels == 0 || src_rate == 0 || dst_rate == 0 {
        return Err("resample: bad parameters".into());
    }
    if src_rate == dst_rate {
        return Ok(src.to_vec());
    }
    let frames = src.len() / channels;
    let ratio = dst_rate as f64 / src_rate as f64;
    let out_frames = ((frames as f64) * ratio).round() as usize;
    let cutoff = ratio.min(1.0);
    const TAPS: i64 = 16;
    let half = (TAPS as f64 / cutoff).ceil() as i64;
    let mut out = vec![0f32; out_frames * channels];
    use rayon::prelude::*;
    out.par_chunks_mut(channels).enumerate().for_each(|(i, frame)| {
        let pos = i as f64 / ratio;
        let center = pos.floor() as i64;
        let mut acc = [0f64; 8];
        let mut wsum = 0f64;
        for k in (center - half + 1)..=(center + half) {
            if k < 0 || k >= frames as i64 {
                continue;
            }
            let x = pos - k as f64;
            let t = x / half as f64;
            if t.abs() >= 1.0 {
                continue;
            }
            let window = 0.42 + 0.5 * (std::f64::consts::PI * t).cos() + 0.08 * (2.0 * std::f64::consts::PI * t).cos();
            let w = cutoff * sinc(x * cutoff) * window;
            wsum += w;
            for c in 0..channels.min(8) {
                acc[c] += w * src[k as usize * channels + c] as f64;
            }
        }
        let norm = if wsum.abs() > 1e-9 { 1.0 / wsum } else { 0.0 };
        for c in 0..channels.min(8) {
            frame[c] = (acc[c] * norm) as f32;
        }
    });
    Ok(out)
}

/// Encodes a canonical RIFF/WAVE file: 16-bit PCM or 32-bit IEEE float.
pub fn encode_wav(samples: &[f32], channels: u16, rate: u32, bits: u32) -> Result<Vec<u8>> {
    if channels == 0 || rate == 0 {
        return Err("wav: bad parameters".into());
    }
    let (fmt, bps): (u16, u16) = match bits {
        16 => (1, 16),
        32 => (3, 32),
        _ => return Err("wav: bits must be 16 or 32".into()),
    };
    let data_len = samples.len() * (bps as usize / 8);
    let mut v = Vec::with_capacity(44 + data_len);
    let block = channels * (bps / 8);
    v.extend_from_slice(b"RIFF");
    v.extend_from_slice(&((36 + data_len) as u32).to_le_bytes());
    v.extend_from_slice(b"WAVEfmt ");
    v.extend_from_slice(&16u32.to_le_bytes());
    v.extend_from_slice(&fmt.to_le_bytes());
    v.extend_from_slice(&channels.to_le_bytes());
    v.extend_from_slice(&rate.to_le_bytes());
    v.extend_from_slice(&(rate * block as u32).to_le_bytes());
    v.extend_from_slice(&block.to_le_bytes());
    v.extend_from_slice(&bps.to_le_bytes());
    v.extend_from_slice(b"data");
    v.extend_from_slice(&(data_len as u32).to_le_bytes());
    for &s in samples {
        if bps == 16 {
            let q = (s.clamp(-1.0, 1.0) * 32767.0).round() as i16;
            v.extend_from_slice(&q.to_le_bytes());
        } else {
            v.extend_from_slice(&s.to_le_bytes());
        }
    }
    Ok(v)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wav_round_trip() {
        let src: Vec<f32> = (0..4800).map(|i| (i as f32 * 0.05).sin() * 0.5).collect();
        let wav = encode_wav(&src, 1, 48000, 16).unwrap();
        let (c, r, s) = decode(wav, "wav").unwrap();
        assert_eq!((c, r), (1, 48000));
        assert_eq!(s.len(), src.len());
        assert!(s.iter().zip(&src).all(|(a, b)| (a - b).abs() < 1e-3));
    }

    #[test]
    fn resample_keeps_a_sine() {
        let src: Vec<f32> = (0..44100).map(|i| (i as f32 * 440.0 * std::f32::consts::TAU / 44100.0).sin()).collect();
        let out = resample(&src, 1, 44100, 48000).unwrap();
        assert_eq!(out.len(), 48000);
        // Compare against the ideal sine away from the edges.
        for i in 1000..2000 {
            let ideal = (i as f32 * 440.0 * std::f32::consts::TAU / 48000.0).sin();
            assert!((out[i] - ideal).abs() < 0.01, "{i}: {} vs {ideal}", out[i]);
        }
    }
}
