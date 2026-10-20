package org.cellgarden.offline.voice;

import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.MediaRecorder;
import android.media.audiofx.AcousticEchoCanceler;
import android.media.audiofx.NoiseSuppressor;
import android.os.SystemClock;
import java.util.Arrays;

// One intentional, memory-only, bounded recording. Never starts a service or
// captures playback audio. Lifecycle cancellation comes from MatchVoice.
public final class MatchVoiceRecorder {
    private final short[] samples = new short[16000 * 5];
    private volatile int count;
    private volatile boolean running;
    private Thread worker;
    private AudioRecord recorder;
    private AcousticEchoCanceler echo;
    private NoiseSuppressor noise;

    public boolean start() {
        try {
            int size = AudioRecord.getMinBufferSize(16000, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            if (size <= 0) return false;
            recorder = new AudioRecord(MediaRecorder.AudioSource.VOICE_COMMUNICATION, 16000,
                AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, Math.max(size, 6400));
            if (recorder.getState() != AudioRecord.STATE_INITIALIZED) { release(); return false; }
            // Effects are optional on devices; absence must not prevent speech.
            try { if (AcousticEchoCanceler.isAvailable()) { echo = AcousticEchoCanceler.create(recorder.getAudioSessionId()); if (echo != null) echo.setEnabled(true); } } catch (RuntimeException ignored) { }
            try { if (NoiseSuppressor.isAvailable()) { noise = NoiseSuppressor.create(recorder.getAudioSessionId()); if (noise != null) noise.setEnabled(true); } } catch (RuntimeException ignored) { }
            recorder.startRecording();
            if (recorder.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) { release(); return false; }
            running = true;
            worker = new Thread(this::capture, "BallVoiceCapture"); worker.start(); return true;
        } catch (RuntimeException error) { release(); return false; }
    }
    private void capture() {
        long deadline = SystemClock.elapsedRealtime() + 5000;
        try {
            while (running && count < samples.length && SystemClock.elapsedRealtime() < deadline) {
                int n = recorder.read(samples, count, Math.min(320, samples.length-count), AudioRecord.READ_NON_BLOCKING);
                if (n < 0) break;
                count += n;
                if (n == 0) Thread.sleep(5);
            }
        } catch (InterruptedException ignored) { Thread.currentThread().interrupt(); }
          catch (RuntimeException ignored) { }
        finally { running = false; release(); }
    }
    public boolean isRunning() { return running; }
    public short[] finish() {
        running = false;
        if (worker != null) {
            try { worker.join(150); } catch (InterruptedException ignored) { Thread.currentThread().interrupt(); }
            if (worker.isAlive()) return new short[0];
        }
        return Arrays.copyOf(samples, count);
    }
    public void cancel() { finish(); }
    private void release() {
        if (recorder != null) { try { recorder.stop(); } catch (RuntimeException ignored) { } }
        if (echo != null) { echo.release(); echo = null; }
        if (noise != null) { noise.release(); noise = null; }
        if (recorder != null) { recorder.release(); recorder = null; }
    }
}
