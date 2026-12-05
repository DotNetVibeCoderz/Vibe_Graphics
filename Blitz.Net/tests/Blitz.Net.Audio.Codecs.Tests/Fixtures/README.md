# Test fixtures: provenance

Both files were generated for this repository with ffmpeg from pure sine tones (lavfi `sine` source), so they contain no third-party material:

| File | Command |
|---|---|
| `tone_stereo_44k.ogg` | `ffmpeg -f lavfi -i "sine=frequency=440:duration=0.5:sample_rate=44100" -f lavfi -i "sine=frequency=660:duration=0.5:sample_rate=44100" -filter_complex "[0:a][1:a]amerge=inputs=2[a]" -map "[a]" -c:a libvorbis -q:a 3 tone_stereo_44k.ogg` |
| `tone_mono_22k.mp3` | `ffmpeg -f lavfi -i "sine=frequency=440:duration=0.5:sample_rate=22050" -ac 1 -c:a libmp3lame -b:a 48k tone_mono_22k.mp3` |

The OGG has 440 Hz on the left and 660 Hz on the right. The MP3 is a 440 Hz mono tone. The tests also use the gallery's `music.ogg`, which was synthesised in code and then encoded with ffmpeg's libvorbis.
