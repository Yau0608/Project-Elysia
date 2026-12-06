using System;
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public class StreamingAudioPlayer : MonoBehaviour
{
    private readonly Queue<float> audioBuffer = new Queue<float>();
    private readonly object audioBufferLock = new object();
    private bool isReceiving = false;
    private AudioSource audioSource;
    private int sourceSampleRate = 32000;
    private int outputSampleRate = 48000;
    private float stopAfterBufferDrainAt = -1f;
    private float drainDelaySeconds = 0.15f;
    // Silence appended once the producer stops. Unity's audio callback runs ahead of the
    // playhead, so the buffer going empty does not mean the last samples have been heard.
    // This pad keeps the drain timer (and any read-ahead) from expiring before the final
    // sentence finishes playing.
    private const float trailingSilenceSeconds = 0.4f;

    // Timing of the current turn, measured on the audio clock so it is not affected by
    // frame rate. The clock starts when the user releases the mic and stops at the first
    // sample that actually reaches the output, which is the moment she becomes audible.
    private double turnStartedAtDspTime = 0.0;
    private double firstSoundAtDspTime = 0.0;
    private bool firstSoundSeen = false;
    private bool firstSoundLogged = false;

    // This allows other scripts (like ConnectionManager) to know when the audio actually finishes
    public Action OnStreamComplete;

    void Awake()
    {
        audioSource = GetComponent<AudioSource>();
        outputSampleRate = AudioSettings.outputSampleRate;
        audioSource.loop = true;
        ConfigureStreamingClip(outputSampleRate);
    }

    void ConfigureStreamingClip(int sampleRate)
    {
        if (audioSource.isPlaying)
        {
            audioSource.Stop();
        }

        audioSource.clip = AudioClip.Create(
            "StreamDummy",
            Math.Max(sampleRate, 1024),
            1,
            sampleRate,
            true,
            OnAudioRead
        );
    }

    /// <summary>
    /// Starts the timing for a turn at the moment the user releases the mic.
    /// </summary>
    public void MarkTurnStart(double dspTime)
    {
        turnStartedAtDspTime = dspTime;
        firstSoundAtDspTime = 0.0;
        firstSoundSeen = false;
        firstSoundLogged = false;
    }

    public void StartReceiving(int sampleRate)
    {
        lock (audioBufferLock)
        {
            audioBuffer.Clear();
        }

        sourceSampleRate = sampleRate > 0 ? sampleRate : outputSampleRate;
        AudioSettings.GetDSPBufferSize(out int bufferLength, out int numBuffers);
        drainDelaySeconds = Mathf.Max(0.1f, (bufferLength * numBuffers) / (float)sourceSampleRate + 0.05f);
        stopAfterBufferDrainAt = -1f;
        ConfigureStreamingClip(sourceSampleRate);
        isReceiving = true;
        Debug.Log($"[STREAM] Source sample rate: {sourceSampleRate}, output sample rate: {outputSampleRate}");
        Debug.Log($"[LATENCY] mic_release->stream_start={AudioSettings.dspTime - turnStartedAtDspTime:F2}s");
        audioSource.Play();
    }

    public void AddChunkBase64(string base64)
    {
        // 1. Decode Base64 string to raw bytes
        byte[] pcmBytes = Convert.FromBase64String(base64);

        // 2. Convert 16-bit PCM bytes to floats (-1.0 to 1.0) for Unity
        lock (audioBufferLock)
        {
            for (int i = 0; i < pcmBytes.Length; i += 2)
            {
                short sample16 = BitConverter.ToInt16(pcmBytes, i);
                audioBuffer.Enqueue(sample16 / 32768f);
            }
        }
    }

    public void StopReceiving()
    {
        // The producer is done, but the callback has only *handed out* the last samples —
        // the read-ahead still has to be played. Append a short tail of silence so the
        // buffer stays non-empty until the real audio has actually been heard; otherwise
        // Update() stops the source and clips the end of the final sentence.
        lock (audioBufferLock)
        {
            int padFrames = Mathf.CeilToInt(sourceSampleRate * trailingSilenceSeconds);
            for (int i = 0; i < padFrames; i++)
            {
                audioBuffer.Enqueue(0f);
            }
        }
        isReceiving = false;
    }

    void OnAudioRead(float[] data)
    {
        bool hadAudio = false;
        lock (audioBufferLock)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (audioBuffer.Count > 0)
                {
                    data[i] = audioBuffer.Dequeue();
                    hadAudio = true;
                }
                else
                {
                    data[i] = 0f;
                }
            }
        }

        // This runs on the audio thread, so only record the timestamp here and let Update
        // log it. The first non-empty read is the first sample that reaches the speaker.
        if (hadAudio && !firstSoundSeen)
        {
            firstSoundSeen = true;
            firstSoundAtDspTime = AudioSettings.dspTime;
        }
    }

    void Update()
    {
        if (firstSoundSeen && !firstSoundLogged)
        {
            firstSoundLogged = true;
            Debug.Log($"[LATENCY] mic_release->first_sound={firstSoundAtDspTime - turnStartedAtDspTime:F2}s");
        }

        // If Python finished sending, AND we finished playing the last chunk in the buffer...
        int bufferedSampleCount;
        lock (audioBufferLock)
        {
            bufferedSampleCount = audioBuffer.Count;
        }

        if (!isReceiving && bufferedSampleCount <= 0 && audioSource.isPlaying)
        {
            if (stopAfterBufferDrainAt < 0f)
            {
                stopAfterBufferDrainAt = Time.unscaledTime + drainDelaySeconds;
            }
            else if (Time.unscaledTime >= stopAfterBufferDrainAt)
            {
                audioSource.Stop();
                stopAfterBufferDrainAt = -1f;
                OnStreamComplete?.Invoke(); // Fire the event to reset her face!
            }
        }
        else
        {
            stopAfterBufferDrainAt = -1f;
        }
    }
}
