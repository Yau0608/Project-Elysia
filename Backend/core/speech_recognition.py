from faster_whisper import WhisperModel
import pyaudio
import wave
import keyboard
import pyperclip
import os
import tempfile

class SpeechRecognizer:
    def __init__(self):
        model_size = os.getenv("WHISPER_MODEL_SIZE", "large-v3")
        self.transcribe_language = os.getenv("WHISPER_LANGUAGE", "zh")
        self.transcribe_beam_size = int(os.getenv("WHISPER_BEAM_SIZE", "1"))
        self.transcribe_best_of = int(os.getenv("WHISPER_BEST_OF", "1"))
        self.transcribe_temperature = float(os.getenv("WHISPER_TEMPERATURE", "0"))
        self.use_vad_filter = os.getenv("WHISPER_VAD_FILTER", "true").lower() == "true"
        self.model = WhisperModel(model_size, device="cuda", compute_type="float16")
        print("Faster-Whisper model loaded.")
        
    def record_audio(self, filename="temp_recording.wav", sample_rate=16000):
        # Audio recording parameters
        CHUNK = 1024
        FORMAT = pyaudio.paInt16
        CHANNELS = 1
        
        p = pyaudio.PyAudio()
        stream = p.open(format=FORMAT,
                       channels=CHANNELS,
                       rate=sample_rate,
                       input=True,
                       frames_per_buffer=CHUNK)
        
        print("Press and hold SPACE to record, release to stop...")
        frames = []
        
        keyboard.wait('space')
        print("Recording... (Release SPACE to stop)")
        
        while keyboard.is_pressed('space'):
            data = stream.read(CHUNK)
            frames.append(data)
        
        print("Recording stopped!")
        
        stream.stop_stream()
        stream.close()
        p.terminate()
        
        wf = wave.open(filename, 'wb')
        wf.setnchannels(CHANNELS)
        wf.setsampwidth(p.get_sample_size(FORMAT))
        wf.setframerate(sample_rate)
        wf.writeframes(b''.join(frames))
        wf.close()
        
        return filename

    def record_and_transcribe(self):
        temp_file = self.record_audio()
        transcribed_text = self.transcribe_file(temp_file)
        #result = self.model.transcribe(temp_file, language="en")
        #transcribed_text = result['text']
        
        # Save to file and clipboard
        with open("latest_transcription.txt", "w", encoding='utf-8') as f:
            f.write(transcribed_text)
        pyperclip.copy(transcribed_text)
        
        print("Text has been copied to clipboard and saved to latest_transcription.txt!")
        return transcribed_text 

    def transcribe_file(self, audio_file_path, write_latest_file=True):
        """
        Transcribe an existing audio file
        
        Args:
            audio_file_path (str): Path to the audio file to transcribe
            write_latest_file (bool): Whether to mirror text to latest_transcription.txt (CLI helper)
            
        Returns:
            str: The transcribed text
        """
        try:
            print(f"Transcribing file with faster-whisper: {audio_file_path}")
            segments, info = self.model.transcribe(
                audio_file_path,
                language=self.transcribe_language,
                beam_size=self.transcribe_beam_size,
                best_of=self.transcribe_best_of,
                temperature=self.transcribe_temperature,
                condition_on_previous_text=False,
                vad_filter=self.use_vad_filter
            )
            print(f"Detected language: '{info.language}' with probability {info.language_probability:.2f}")
            transcribed_text = "".join(segment.text for segment in segments).strip()

            if write_latest_file:
                with open("latest_transcription.txt", "w", encoding='utf-8') as f:
                    f.write(transcribed_text)

            print(f"Transcription complete: {transcribed_text}")
            return transcribed_text

        except Exception as e:
            print(f"Error transcribing file: {e}")
            return f"Error during transcription: {str(e)}"

    def transcribe_audio_data(self, audio_data, sample_rate=44100, channels=1, max_duration_seconds=None):
        """
        Transcribes raw 16-bit PCM audio data received as bytes using a per-request
        temporary WAV file so concurrent requests never overwrite each other.
        """
        if not audio_data:
            print("[STT] Empty audio buffer received; skipping transcription.")
            return ""

        try:
            frame_rate = int(sample_rate)
            if frame_rate <= 0:
                frame_rate = 44100
        except (TypeError, ValueError):
            frame_rate = 44100

        try:
            num_channels = int(channels)
            if num_channels <= 0:
                num_channels = 1
        except (TypeError, ValueError):
            num_channels = 1

        sample_width = 2  # 2 bytes for 16-bit signed PCM
        bytes_per_second = frame_rate * sample_width * num_channels
        duration_sec = len(audio_data) / float(bytes_per_second) if bytes_per_second > 0 else 0.0

        if max_duration_seconds is not None and max_duration_seconds > 0 and duration_sec > max_duration_seconds:
            raise ValueError(
                f"Audio duration {duration_sec:.1f}s exceeds max allowed {max_duration_seconds:.1f}s"
            )

        print(
            f"[STT] Writing {duration_sec:.2f}s of audio "
            f"({frame_rate}Hz, {num_channels}ch, {len(audio_data)} bytes)"
        )

        # Allocate a unique temp file per request and close it before passing to faster-whisper (Windows safe).
        tmp = tempfile.NamedTemporaryFile(prefix="elysia_stt_", suffix=".wav", delete=False)
        temp_path = tmp.name
        tmp.close()

        try:
            with wave.open(temp_path, 'wb') as wf:
                wf.setnchannels(num_channels)
                wf.setsampwidth(sample_width)
                wf.setframerate(frame_rate)
                wf.writeframes(audio_data)

            return self.transcribe_file(temp_path, write_latest_file=False)
        finally:
            try:
                if os.path.exists(temp_path):
                    os.remove(temp_path)
            except OSError as cleanup_err:
                print(f"[STT] Warning: failed to remove temp WAV {temp_path}: {cleanup_err}")

