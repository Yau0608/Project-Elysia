using System;
using System.IO;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

public struct RecordedAudio
{
    public byte[] PcmBytes;
    public int SampleRate;
    public int Channels;

    public float DurationSeconds => (SampleRate > 0 && Channels > 0 && PcmBytes != null)
        ? PcmBytes.Length / (float)(SampleRate * Channels * 2)
        : 0f;
}

/// <summary>
/// Captures arbitrary-length microphone audio using a looping Unity AudioClip ring buffer
/// and chunked 16-bit mono PCM accumulation. Pure C# class (no MonoBehaviour/Scene wiring needed).
/// </summary>
public sealed class MicrophoneRecorder : IDisposable
{
    public bool IsRecording { get; private set; }
    public string DeviceName { get; private set; }
    public int ActiveSampleRate { get; private set; } = 16000;
    public int ActiveChannels { get; private set; } = 1;
    public float CurrentInputLevel { get; private set; }

    private AudioClip recordingClip;
    private MemoryStream pcmStream;
    private int lastReadPosition;
    private double startedAtDspTime;
    private float maxDurationSeconds;
#if UNITY_ANDROID && !UNITY_EDITOR
    private bool permissionRequestInFlight;
#endif

    public bool InitializeDefaultDevice()
    {
        if (!EnsureMicrophonePermission(requestIfMissing: true))
        {
            return false;
        }

        if (Microphone.devices.Length > 0)
        {
            DeviceName = Microphone.devices[0];
            Debug.Log("[MIC] Found microphone: " + DeviceName);
            return true;
        }

        Debug.LogError("[MIC] No microphone found!");
        return false;
    }

    public bool Start(int targetSampleRate = 16000, int ringBufferSeconds = 10, float maxRecordingSeconds = 60f)
    {
        if (IsRecording) return false;

        if (!EnsureMicrophonePermission(requestIfMissing: true))
        {
            Debug.LogWarning("[MIC] Waiting for Android microphone permission before recording.");
            return false;
        }

        if (string.IsNullOrEmpty(DeviceName) && !InitializeDefaultDevice())
        {
            return false;
        }

        int desiredSampleRate = ResolveSampleRate(DeviceName, targetSampleRate);
        int bufferSec = Mathf.Max(2, ringBufferSeconds);

        CleanupResources();
        recordingClip = Microphone.Start(DeviceName, true, bufferSec, desiredSampleRate);
        if (recordingClip == null)
        {
            Debug.LogError("[MIC] Microphone.Start returned null for device: " + DeviceName);
            return false;
        }

        ActiveSampleRate = recordingClip.frequency > 0 ? recordingClip.frequency : desiredSampleRate;
        ActiveChannels = Mathf.Max(1, recordingClip.channels);
        lastReadPosition = 0;
        CurrentInputLevel = 0f;
        pcmStream = new MemoryStream(ActiveSampleRate * 2 * 4);
        startedAtDspTime = AudioSettings.dspTime;
        maxDurationSeconds = maxRecordingSeconds;
        IsRecording = true;

        Debug.Log(
            $"[MIC] Started recording: device='{DeviceName}', rate={ActiveSampleRate}Hz, " +
            $"channels={ActiveChannels}, ringBuffer={bufferSec}s, maxDuration={maxDurationSeconds:F0}s"
        );
        return true;
    }

    /// <summary>
    /// Drains newly recorded audio chunks from the ring buffer.
    /// Returns true if maxRecordingSeconds has been reached.
    /// </summary>
    public bool Tick()
    {
        if (!IsRecording) return false;

        DrainBuffer(force: false);
        return maxDurationSeconds > 0f && (AudioSettings.dspTime - startedAtDspTime) >= maxDurationSeconds;
    }

    public RecordedAudio Stop()
    {
        if (!IsRecording)
        {
            return new RecordedAudio
            {
                PcmBytes = Array.Empty<byte>(),
                SampleRate = ActiveSampleRate,
                Channels = 1,
            };
        }

        // Drain any remaining samples before stopping the microphone device.
        DrainBuffer(force: true);
        Microphone.End(DeviceName);
        IsRecording = false;
        CurrentInputLevel = 0f;

        var result = new RecordedAudio
        {
            PcmBytes = pcmStream != null ? pcmStream.ToArray() : Array.Empty<byte>(),
            SampleRate = ActiveSampleRate,
            Channels = 1, // Downmixed to mono during capture.
        };

        CleanupResources();
        return result;
    }

    public void Cancel()
    {
        if (IsRecording)
        {
            if (!string.IsNullOrEmpty(DeviceName))
            {
                Microphone.End(DeviceName);
            }
            IsRecording = false;
        }
        CurrentInputLevel = 0f;
        CleanupResources();
    }

    public void Dispose()
    {
        Cancel();
    }

    private bool EnsureMicrophonePermission(bool requestIfMissing)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (Permission.HasUserAuthorizedPermission(Permission.Microphone))
        {
            return true;
        }

        if (requestIfMissing && !permissionRequestInFlight)
        {
            permissionRequestInFlight = true;
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ =>
            {
                permissionRequestInFlight = false;
                Debug.Log("[MIC] Android microphone permission granted.");
                InitializeDefaultDevice();
            };
            callbacks.PermissionDenied += _ =>
            {
                permissionRequestInFlight = false;
                Debug.LogWarning("[MIC] Android microphone permission denied.");
            };
            callbacks.PermissionDeniedAndDontAskAgain += _ =>
            {
                permissionRequestInFlight = false;
                Debug.LogWarning("[MIC] Android microphone permission denied (don't ask again).");
            };
            Permission.RequestUserPermission(Permission.Microphone, callbacks);
        }
        return false;
#else
        return true;
#endif
    }

    private static int ResolveSampleRate(string deviceName, int preferredRate)
    {
        int rate = preferredRate > 0 ? preferredRate : 16000;
        Microphone.GetDeviceCaps(deviceName, out int minFreq, out int maxFreq);
        if (minFreq == 0 && maxFreq == 0)
        {
            return rate;
        }
        if (maxFreq > 0)
        {
            return Mathf.Clamp(rate, minFreq, maxFreq);
        }
        return Mathf.Max(rate, minFreq);
    }

    private void DrainBuffer(bool force)
    {
        if (!IsRecording || recordingClip == null || pcmStream == null) return;

        int currentPos = Microphone.GetPosition(DeviceName);
        if (currentPos < 0 || currentPos == lastReadPosition) return;

        int clipSamples = recordingClip.samples;
        if (clipSamples <= 0) return;

        int availableSamples = currentPos >= lastReadPosition
            ? currentPos - lastReadPosition
            : (clipSamples - lastReadPosition) + currentPos;

        int drainThreshold = Mathf.Max(256, ActiveSampleRate / 10); // ~0.1s chunks
        if (!force && availableSamples < drainThreshold) return;

        if (currentPos > lastReadPosition)
        {
            AppendSegmentToPcm(lastReadPosition, currentPos - lastReadPosition);
        }
        else
        {
            int tailSamples = clipSamples - lastReadPosition;
            if (tailSamples > 0)
            {
                AppendSegmentToPcm(lastReadPosition, tailSamples);
            }
            if (currentPos > 0)
            {
                AppendSegmentToPcm(0, currentPos);
            }
        }

        lastReadPosition = currentPos;
    }

    private void AppendSegmentToPcm(int startSample, int sampleCount)
    {
        if (sampleCount <= 0 || recordingClip == null || pcmStream == null) return;

        int channels = ActiveChannels;
        float[] samples = new float[sampleCount * channels];
        if (!recordingClip.GetData(samples, startSample)) return;

        double sumSquares = 0.0;
        for (int i = 0; i < sampleCount; i++)
        {
            float monoSample;
            if (channels == 1)
            {
                monoSample = samples[i];
            }
            else
            {
                float sum = 0f;
                int baseIndex = i * channels;
                for (int ch = 0; ch < channels; ch++)
                {
                    sum += samples[baseIndex + ch];
                }
                monoSample = sum / channels;
            }

            float clamped = Mathf.Clamp(monoSample, -1f, 1f);
            sumSquares += clamped * clamped;

            short intSample = (short)Mathf.RoundToInt(clamped * 32767f);
            pcmStream.WriteByte((byte)(intSample & 0xFF));
            pcmStream.WriteByte((byte)((intSample >> 8) & 0xFF));
        }

        CurrentInputLevel = Mathf.Clamp01(Mathf.Sqrt((float)(sumSquares / sampleCount)));
    }

    private void CleanupResources()
    {
        if (pcmStream != null)
        {
            pcmStream.Dispose();
            pcmStream = null;
        }
        if (recordingClip != null)
        {
            UnityEngine.Object.Destroy(recordingClip);
            recordingClip = null;
        }
        lastReadPosition = 0;
    }
}
