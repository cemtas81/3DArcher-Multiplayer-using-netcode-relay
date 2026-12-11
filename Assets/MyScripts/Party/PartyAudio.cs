using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Placeholder sound effects synthesised in code, so the party mode is never silent.
/// Every clip is made once and played through a small pool of sources.
/// </summary>
public static class PartyAudio
{
    public enum Sound
    {
        Pickup, Pop, Explosion, Hit, Headshot, Kill, FireStart, Freeze, Teleport, Jump, Dash,
        Countdown, Go, MatchEnd, Crush, RopeSnap, ShieldHit, Bounce, Death, Respawn,
        UiClick, UiHover,
    }

    public static float Volume = 0.8f;

    private const int k_Rate = 44100;
    private const int k_PoolSize = 24;

    private static readonly Dictionary<Sound, AudioClip> s_Clips = new Dictionary<Sound, AudioClip>();
    private static readonly List<AudioSource> s_Pool = new List<AudioSource>();
    private static Transform s_Root;
    private static int s_Next;
    private static System.Random s_Random = new System.Random(1234);

    /// <summary>Plays in the world when a position is given, flat otherwise.</summary>
    public static void Play(Sound sound, Vector3? position = null, float volume = 1f, float pitch = 1f)
    {
        var clip = Clip(sound);
        var source = NextSource();
        if (clip == null || source == null) return;

        source.transform.position = position ?? Vector3.zero;
        source.spatialBlend = position.HasValue ? 0.85f : 0f;
        source.minDistance = 6f;
        source.maxDistance = 80f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.pitch = pitch * (1f + ((float)s_Random.NextDouble() - 0.5f) * 0.12f);
        source.volume = Volume * volume;
        source.clip = clip;
        source.Play();
    }

    private static AudioSource NextSource()
    {
        if (s_Root == null)
        {
            s_Pool.Clear();
            var root = new GameObject("PartyAudio");
            Object.DontDestroyOnLoad(root);
            s_Root = root.transform;
            for (int i = 0; i < k_PoolSize; i++)
            {
                var go = new GameObject("Voice" + i);
                go.transform.SetParent(s_Root);
                var source = go.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.dopplerLevel = 0f;
                s_Pool.Add(source);
            }
        }

        // Take a free voice, or the oldest one.
        for (int i = 0; i < s_Pool.Count; i++)
        {
            var candidate = s_Pool[(s_Next + i) % s_Pool.Count];
            if (!candidate.isPlaying)
            {
                s_Next = (s_Next + i + 1) % s_Pool.Count;
                return candidate;
            }
        }
        var oldest = s_Pool[s_Next];
        s_Next = (s_Next + 1) % s_Pool.Count;
        return oldest;
    }

    public static AudioClip Clip(Sound sound)
    {
        if (s_Clips.TryGetValue(sound, out var clip) && clip != null) return clip;
        clip = Make(sound);
        s_Clips[sound] = clip;
        return clip;
    }

    private static AudioClip Make(Sound sound)
    {
        switch (sound)
        {
            case Sound.Pickup: return Tones("pickup", new[] { 660f, 990f, 1320f }, 0.07f, 0.5f, Wave.Sine);
            case Sound.Pop: return Noise("pop", 0.12f, 0.9f, 2500f, 40f, 300f);
            case Sound.Explosion: return Noise("explosion", 1.3f, 1f, 600f, 3.2f, 55f);
            case Sound.Hit: return Sweep("hit", 900f, 500f, 0.06f, 0.5f, Wave.Square);
            case Sound.Headshot: return Tones("headshot", new[] { 1568f, 2093f }, 0.09f, 0.55f, Wave.Sine);
            case Sound.Kill: return Tones("kill", new[] { 523f, 784f, 1046f }, 0.09f, 0.5f, Wave.Square);
            case Sound.FireStart: return Noise("fire", 0.7f, 0.6f, 1800f, 3f, 0f);
            case Sound.Freeze: return Sweep("freeze", 2600f, 1200f, 0.35f, 0.35f, Wave.Sine, 30f);
            case Sound.Teleport: return Sweep("teleport", 300f, 1600f, 0.3f, 0.45f, Wave.Sine, 18f);
            case Sound.Jump: return Sweep("jump", 220f, 660f, 0.25f, 0.5f, Wave.Sine);
            case Sound.Dash: return Noise("dash", 0.22f, 0.5f, 3500f, 12f, 0f);
            case Sound.Countdown: return Tones("countdown", new[] { 880f }, 0.12f, 0.5f, Wave.Sine);
            case Sound.Go: return Tones("go", new[] { 1320f }, 0.3f, 0.55f, Wave.Sine);
            case Sound.MatchEnd: return Tones("matchend", new[] { 523f, 659f, 784f, 1046f }, 0.16f, 0.55f, Wave.Square);
            case Sound.Crush: return Noise("crush", 0.8f, 1f, 350f, 4f, 40f);
            case Sound.RopeSnap: return Noise("ropesnap", 0.18f, 0.8f, 4000f, 25f, 0f);
            case Sound.ShieldHit: return Sweep("shield", 1200f, 700f, 0.15f, 0.4f, Wave.Triangle, 50f);
            case Sound.Bounce: return Sweep("bounce", 700f, 1200f, 0.07f, 0.35f, Wave.Triangle);
            case Sound.Death: return Sweep("death", 400f, 120f, 0.45f, 0.45f, Wave.Square);
            case Sound.Respawn: return Tones("respawn", new[] { 392f, 523f, 784f }, 0.08f, 0.45f, Wave.Sine);
            case Sound.UiClick: return Tones("uiclick", new[] { 988f, 1480f }, 0.035f, 0.4f, Wave.Triangle);
            case Sound.UiHover: return Tones("uihover", new[] { 1760f }, 0.022f, 0.25f, Wave.Sine);
            default: return null;
        }
    }

    private enum Wave { Sine, Square, Triangle }

    private static float Osc(Wave wave, float phase)
    {
        switch (wave)
        {
            case Wave.Square: return Mathf.Sin(phase) >= 0f ? 0.6f : -0.6f;
            case Wave.Triangle: return Mathf.PingPong(phase / Mathf.PI, 2f) - 1f;
            default: return Mathf.Sin(phase);
        }
    }

    /// <summary>A short run of notes.</summary>
    private static AudioClip Tones(string name, float[] notes, float noteLength, float gain, Wave wave)
    {
        int perNote = Mathf.CeilToInt(noteLength * k_Rate);
        int total = perNote * notes.Length + perNote / 2;
        var data = new float[total];
        for (int n = 0; n < notes.Length; n++)
        {
            float phase = 0f;
            int start = n * perNote;
            int length = perNote + perNote / 2;
            for (int i = 0; i < length && start + i < total; i++)
            {
                float t = i / (float)length;
                phase += 2f * Mathf.PI * notes[n] / k_Rate;
                data[start + i] += Osc(wave, phase) * gain * Mathf.Exp(-4f * t);
            }
        }
        return Finish(name, data);
    }

    /// <summary>A pitch glide, optionally with vibrato.</summary>
    private static AudioClip Sweep(string name, float from, float to, float length, float gain, Wave wave, float vibrato = 0f)
    {
        int total = Mathf.CeilToInt(length * k_Rate);
        var data = new float[total];
        float phase = 0f;
        for (int i = 0; i < total; i++)
        {
            float t = i / (float)total;
            float frequency = Mathf.Lerp(from, to, t) * (1f + 0.04f * Mathf.Sin(t * vibrato * 2f * Mathf.PI));
            phase += 2f * Mathf.PI * frequency / k_Rate;
            data[i] = Osc(wave, phase) * gain * (1f - t);
        }
        return Finish(name, data);
    }

    /// <summary>Filtered noise with an optional low thump underneath.</summary>
    private static AudioClip Noise(string name, float length, float gain, float cutoff, float decay, float thump)
    {
        int total = Mathf.CeilToInt(length * k_Rate);
        var data = new float[total];
        var random = new System.Random(name.GetHashCode());
        float alpha = Mathf.Clamp01(2f * Mathf.PI * cutoff / k_Rate);
        float low = 0f, phase = 0f;
        for (int i = 0; i < total; i++)
        {
            float t = i / (float)total;
            float white = (float)random.NextDouble() * 2f - 1f;
            low += alpha * (white - low);
            float sample = low * 2.2f;
            if (thump > 0f)
            {
                phase += 2f * Mathf.PI * thump * (1f - 0.6f * t) / k_Rate;
                sample += Mathf.Sin(phase) * Mathf.Exp(-6f * t) * 0.9f;
            }
            data[i] = Mathf.Clamp(sample * gain * Mathf.Exp(-decay * t), -1f, 1f);
        }
        return Finish(name, data);
    }

    private static AudioClip Finish(string name, float[] data)
    {
        // 5 ms fades so nothing clicks.
        int fade = Mathf.Min(data.Length / 4, k_Rate / 200);
        for (int i = 0; i < fade; i++)
        {
            float k = i / (float)fade;
            data[i] *= k;
            data[data.Length - 1 - i] *= k;
        }
        var clip = AudioClip.Create("party_" + name, data.Length, 1, k_Rate, false);
        clip.SetData(data, 0);
        return clip;
    }
}
