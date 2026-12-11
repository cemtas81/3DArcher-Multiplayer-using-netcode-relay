using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Music and the sound of the sea. The menus get a calm loop, a match an upbeat one, and the arena has waves
/// underneath. Real recordings win when they exist: AudioClips at <c>Resources/Music/Menu</c>,
/// <c>Resources/Music/Match</c> and <c>Resources/Music/Sea</c>. Without them the loops are synthesised in code,
/// once, off the main thread, so the game is never silent.
/// </summary>
public class GameMusic : MonoBehaviour
{
    public static GameMusic Instance { get; private set; }

    /// <summary>0..1, from the settings.</summary>
    public static float Volume = GameSettings.DefaultMusicVolume;

    private const int k_Rate = 44100;
    private const float k_FadeSeconds = 1.5f;
    private const float k_MatchLevel = 0.75f; // under the action, the music sits a little lower
    private const float k_SeaLevel = 0.45f;

    private enum Track { Menu = 0, Match = 1 }

    private readonly AudioClip[] clips = new AudioClip[2];
    private readonly Task<float[]>[] making = new Task<float[]>[2];
    private AudioClip seaClip;
    private Task<float[]> makingSea;

    // Two decks, so one track fades out while the next fades in.
    private AudioSource[] decks;
    private readonly float[] levels = new float[2];
    private int live = -1;
    private Track? liveTrack;
    private AudioSource sea;
    private float seaFade;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (Instance != null) return;
        var host = new GameObject("GameMusic");
        DontDestroyOnLoad(host);
        host.AddComponent<GameMusic>();
    }

    private void Awake()
    {
        Instance = this;
        decks = new[] { NewSource("Deck A"), NewSource("Deck B") };
        sea = NewSource("Sea");

        clips[(int)Track.Menu] = Resources.Load<AudioClip>("Music/Menu");
        clips[(int)Track.Match] = Resources.Load<AudioClip>("Music/Match");
        seaClip = Resources.Load<AudioClip>("Music/Sea");
        if (clips[(int)Track.Menu] == null) making[(int)Track.Menu] = Task.Run(() => MusicSynth.Menu(k_Rate));
        if (clips[(int)Track.Match] == null) making[(int)Track.Match] = Task.Run(() => MusicSynth.Match(k_Rate));
        if (seaClip == null) makingSea = Task.Run(() => MusicSynth.Sea(k_Rate));
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private AudioSource NewSource(string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = true;
        source.spatialBlend = 0f;
        source.priority = 0;
        source.volume = 0f;
        source.dopplerLevel = 0f;
        return source;
    }

    private static bool InMatch
    {
        get
        {
            string scene = SceneManager.GetActiveScene().name;
            return scene != GameShell.TitleScene && scene != GameShell.LobbyScene;
        }
    }

    private void Update()
    {
        Collect();

        bool match = InMatch;
        var wanted = match ? Track.Match : Track.Menu;
        if (liveTrack != wanted && clips[(int)wanted] != null)
        {
            live = live < 0 ? 0 : 1 - live;
            decks[live].clip = clips[(int)wanted];
            decks[live].time = 0f;
            decks[live].Play();
            liveTrack = wanted;
        }

        float step = Time.unscaledDeltaTime / k_FadeSeconds;
        float level = Volume * (match ? k_MatchLevel : 1f);
        for (int i = 0; i < decks.Length; i++)
        {
            levels[i] = Mathf.MoveTowards(levels[i], i == live ? 1f : 0f, step);
            decks[i].volume = levels[i] * level;
            if (i != live && levels[i] <= 0f && decks[i].isPlaying) decks[i].Stop();
        }

        // The sea is a sound effect of the arena: it follows the effects volume.
        seaFade = Mathf.MoveTowards(seaFade, match ? 1f : 0f, step);
        if (seaClip != null && seaFade > 0f && !sea.isPlaying)
        {
            sea.clip = seaClip;
            sea.Play();
        }
        sea.volume = seaFade * k_SeaLevel * PartyAudio.Volume;
        if (seaFade <= 0f && sea.isPlaying) sea.Stop();
    }

    // Turns finished synthesis into clips (AudioClip calls must happen on the main thread).
    private void Collect()
    {
        for (int i = 0; i < making.Length; i++)
        {
            if (making[i] == null || !making[i].IsCompleted) continue;
            clips[i] = ToClip(making[i], i == (int)Track.Menu ? "music_menu" : "music_match");
            making[i] = null;
        }
        if (makingSea != null && makingSea.IsCompleted)
        {
            seaClip = ToClip(makingSea, "ambience_sea");
            makingSea = null;
        }
    }

    private static AudioClip ToClip(Task<float[]> task, string name)
    {
        if (task.IsFaulted || task.Result == null)
        {
            Debug.LogWarning($"Could not make {name}: {task.Exception?.GetBaseException().Message}");
            return null;
        }
        float[] interleaved = task.Result;
        var clip = AudioClip.Create(name, interleaved.Length / 2, 2, k_Rate, false);
        clip.SetData(interleaved, 0);
        return clip;
    }
}

/// <summary>
/// Placeholder music, written note by note: drums, bass, arpeggios, pads and a lead, mixed to stereo.
/// Everything that rings past the end wraps round to the start, so each loop joins without a seam.
/// Pure maths on plain arrays, safe to run on a worker thread.
/// </summary>
internal static class MusicSynth
{
    private const float TwoPi = Mathf.PI * 2f;

    private sealed class Mix
    {
        public readonly int Rate, Length;
        public readonly float[] DrumL, DrumR, MusicL, MusicR;
        public readonly System.Random Random = new System.Random(7);

        public Mix(int rate, int length)
        {
            Rate = rate;
            Length = length;
            DrumL = new float[length];
            DrumR = new float[length];
            MusicL = new float[length];
            MusicR = new float[length];
        }

        public void Drum(int index, float left, float right)
        {
            index %= Length;
            DrumL[index] += left;
            DrumR[index] += right;
        }

        public void Music(int index, float value, float pan)
        {
            index %= Length;
            MusicL[index] += value * (1f - pan) * 0.5f;
            MusicR[index] += value * (1f + pan) * 0.5f;
        }

        public float Noise() => (float)(Random.NextDouble() * 2.0 - 1.0);
    }

    private static float Hz(int midi) => 440f * Mathf.Pow(2f, (midi - 69) / 12f);

    private static float Alpha(float cutoff, int rate) => 1f - Mathf.Exp(-TwoPi * cutoff / rate);

    // ---------------------------------------------------------------- songs

    private static readonly int[][] s_MatchChords = { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 55, 60, 64 }, new[] { 55, 59, 62 } }; // Am F C G
    private static readonly int[] s_MatchRoots = { 45, 41, 36, 43 };

    // Eight bars of eighth notes for the second half: -1 rests, -2 holds the note before.
    private static readonly int[] s_Lead =
    {
        76, -2, 74, 72, 74, -2, 69, -1,
        72, -2, 74, 76, 79, -2, 76, -1,
        76, -2, 79, -2, 76, 74, 72, -1,
        74, -2, -2, -2, 71, -2, 74, -1,
        76, -2, 74, 72, 74, -2, 69, -1,
        72, -2, 74, 76, 79, -2, 76, -1,
        76, -2, 79, -2, 76, 74, 72, -1,
        74, -2, 76, -2, 74, -2, -2, -1,
    };

    /// <summary>The match: 124 bpm, 16 bars. A groove first, then pads and a hook on top.</summary>
    public static float[] Match(int rate)
    {
        const float bpm = 124f;
        const int bars = 16;
        float beat = 60f / bpm;
        int beatSamples = Mathf.RoundToInt(beat * rate);
        var mix = new Mix(rate, beatSamples * 4 * bars);

        for (int bar = 0; bar < bars; bar++)
        {
            int[] chord = s_MatchChords[bar % 4];
            int root = s_MatchRoots[bar % 4];
            bool second = bar >= 8;
            int barStart = bar * beatSamples * 4;

            for (int b = 0; b < 4; b++)
            {
                int at = barStart + b * beatSamples;
                Kick(mix, at, 0.9f);
                if (b == 1 || b == 3) Clap(mix, at, 0.38f);
                Hat(mix, at + beatSamples / 2, 0.16f);
                if (second) Hat(mix, at + beatSamples / 4 * 3, 0.06f);
            }

            // Bass in eighths, jumping the octave on the off-beats.
            for (int e = 0; e < 8; e++)
            {
                int note = root + (e % 2 == 1 && e % 4 == 3 ? 12 : 0);
                Bass(mix, barStart + e * beatSamples / 2, beatSamples / 2 * 9 / 10, note, 0.34f);
            }

            // Arpeggio in sixteenths, bouncing left and right.
            int[] shape = { 0, 1, 2, 1, 0, 1, 2, 3 };
            for (int s = 0; s < 16; s++)
            {
                int step = shape[s % shape.Length];
                int note = (step == 3 ? chord[0] + 12 : chord[step]) + 12;
                Pluck(mix, barStart + s * beatSamples / 4, beatSamples / 4, note, second ? 0.065f : 0.085f, s % 2 == 0 ? -0.35f : 0.35f, 13f);
            }

            if (second)
            {
                Pad(mix, barStart, beatSamples * 4, chord, 0.045f);
                for (int e = 0; e < 8; e++)
                {
                    int note = s_Lead[(bar - 8) * 8 + e];
                    if (note < 0) continue;
                    int length = 1;
                    while ((bar - 8) * 8 + e + length < s_Lead.Length && s_Lead[(bar - 8) * 8 + e + length] == -2) length++;
                    Lead(mix, barStart + e * beatSamples / 2, length * beatSamples / 2 - rate / 100, note, 0.11f);
                }
            }
        }
        return Master(mix, beatSamples, 0.35f, 1.15f);
    }

    private static readonly int[][] s_MenuChords = { new[] { 60, 64, 67 }, new[] { 57, 60, 64 }, new[] { 57, 60, 65 }, new[] { 55, 59, 62 } }; // C Am F G
    private static readonly int[] s_MenuRoots = { 36, 45, 41, 43 };

    /// <summary>The menus: 92 bpm, 8 bars of pads and a soft arpeggio.</summary>
    public static float[] Menu(int rate)
    {
        const float bpm = 92f;
        const int bars = 8;
        float beat = 60f / bpm;
        int beatSamples = Mathf.RoundToInt(beat * rate);
        var mix = new Mix(rate, beatSamples * 4 * bars);

        for (int bar = 0; bar < bars; bar++)
        {
            int[] chord = s_MenuChords[bar % 4];
            int barStart = bar * beatSamples * 4;
            Pad(mix, barStart, beatSamples * 4, chord, 0.06f);
            Bass(mix, barStart, beatSamples * 2 - rate / 50, s_MenuRoots[bar % 4], 0.22f);
            Bass(mix, barStart + beatSamples * 2, beatSamples * 2 - rate / 50, s_MenuRoots[bar % 4] + 7, 0.16f);

            int[] shape = { 0, 1, 2, 3, 2, 1, 0, 2 };
            for (int e = 0; e < 8; e++)
            {
                int step = shape[e];
                int note = (step == 3 ? chord[0] + 12 : chord[step]) + 12;
                Pluck(mix, barStart + e * beatSamples / 2, beatSamples, note, 0.075f, e % 2 == 0 ? -0.3f : 0.3f, 5f);
            }

            Kick(mix, barStart, 0.45f);
            Kick(mix, barStart + beatSamples * 2, 0.35f);
            if (bar >= 4)
                for (int e = 0; e < 8; e++) Hat(mix, barStart + e * beatSamples / 2, e % 2 == 1 ? 0.06f : 0.03f);
        }
        return Master(mix, beatSamples * 2, 0.15f, 1f);
    }

    /// <summary>Waves on the shore: rumbling noise that swells and falls, with a hiss on each crest.</summary>
    public static float[] Sea(int rate)
    {
        float seconds = 18f;
        int length = Mathf.RoundToInt(seconds * rate);
        int overlap = rate * 2;
        var random = new System.Random(11);
        var raw = new float[(length + overlap) * 2];
        for (int channel = 0; channel < 2; channel++)
        {
            float brown = 0f, low = 0f, hissLow = 0f;
            float phase = channel == 0 ? 0f : 0.9f;
            for (int i = 0; i < length + overlap; i++)
            {
                float t = (float)i / rate;
                float white = (float)(random.NextDouble() * 2.0 - 1.0);
                brown = brown * 0.996f + white * 0.05f;
                low += (brown - low) * 0.08f;
                // Two swells that both fit the loop a whole number of times (6 s and 9 s).
                float swell = 0.5f + 0.5f * Mathf.Sin(TwoPi * t / 6f + phase);
                float slow = 0.5f + 0.5f * Mathf.Sin(TwoPi * t / 9f + phase * 2f);
                float wave = Mathf.Pow(swell, 2f) * (0.55f + 0.45f * slow);
                hissLow += (white - hissLow) * 0.3f;
                float hiss = (white - hissLow) * Mathf.Pow(swell, 4f) * 0.08f;
                raw[i * 2 + channel] = low * (0.25f + 0.75f * wave) * 1.6f + hiss;
            }
        }
        // Fold the tail over the start, so the end runs into the beginning.
        var data = new float[length * 2];
        for (int i = 0; i < length; i++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                float value = raw[i * 2 + channel];
                if (i < overlap)
                {
                    float k = (float)i / overlap;
                    value = value * Mathf.Sqrt(k) + raw[(length + i) * 2 + channel] * Mathf.Sqrt(1f - k);
                }
                data[i * 2 + channel] = value;
            }
        }
        float peak = 0f;
        foreach (float value in data) peak = Mathf.Max(peak, Mathf.Abs(value));
        float scale = peak > 0f ? 0.7f / peak : 1f;
        for (int i = 0; i < data.Length; i++) data[i] *= scale;
        return data;
    }

    // ---------------------------------------------------------------- instruments

    private static void Kick(Mix mix, int start, float gain)
    {
        int length = (int)(0.35f * mix.Rate);
        float phase = 0f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / mix.Rate;
            float frequency = 48f + 110f * Mathf.Exp(-t * 28f);
            phase += TwoPi * frequency / mix.Rate;
            float value = Mathf.Sin(phase) * Mathf.Exp(-t * 7.5f) * gain;
            if (t < 0.003f) value += mix.Noise() * 0.15f * gain;
            mix.Drum(start + i, value, value);
        }
    }

    private static void Clap(Mix mix, int start, float gain)
    {
        int length = (int)(0.25f * mix.Rate);
        float low = 0f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / mix.Rate;
            float white = mix.Noise();
            low += (white - low) * 0.25f;
            float high = white - low;
            // A clap is a few hands a moment apart.
            float envelope = Mathf.Max(Mathf.Exp(-t * 20f), Mathf.Max(t > 0.011f ? Mathf.Exp(-(t - 0.011f) * 60f) : 0f, t > 0.022f ? Mathf.Exp(-(t - 0.022f) * 60f) : 0f) * 0.8f);
            float body = Mathf.Sin(TwoPi * 190f * t) * Mathf.Exp(-t * 30f) * 0.3f;
            float value = (high * envelope + body) * gain;
            mix.Drum(start + i, value * 0.9f, value);
        }
    }

    private static void Hat(Mix mix, int start, float gain)
    {
        int length = (int)(0.06f * mix.Rate);
        float low = 0f;
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / mix.Rate;
            float white = mix.Noise();
            low += (white - low) * 0.6f;
            float value = (white - low) * Mathf.Exp(-t * 70f) * gain;
            mix.Drum(start + i, value, value * 0.8f);
        }
    }

    private static void Bass(Mix mix, int start, int length, int midi, float gain)
    {
        float frequency = Hz(midi);
        float phase = 0f, low = 0f, lower = 0f;
        int release = Mathf.Min(length / 4, mix.Rate / 100);
        for (int i = 0; i < length; i++)
        {
            float t = (float)i / mix.Rate;
            phase += frequency / mix.Rate;
            phase -= Mathf.Floor(phase);
            float saw = phase * 2f - 1f;
            float cutoff = 250f + 700f * Mathf.Exp(-t * 9f);
            float a = Alpha(cutoff, mix.Rate);
            low += (saw - low) * a;
            lower += (low - lower) * a;
            float envelope = Mathf.Min(1f, t / 0.004f) * (0.6f + 0.4f * Mathf.Exp(-t * 5f));
            if (i > length - release) envelope *= (float)(length - i) / release;
            mix.Music(start + i, lower * envelope * gain, 0f);
        }
    }

    private static void Pluck(Mix mix, int start, int length, int midi, float gain, float pan, float decay)
    {
        float frequency = Hz(midi);
        float phase = 0f, low = 0f;
        float a = Alpha(3200f, mix.Rate);
        int ring = Mathf.Max(length, (int)(mix.Rate * 4f / decay));
        for (int i = 0; i < ring; i++)
        {
            float t = (float)i / mix.Rate;
            phase += frequency / mix.Rate;
            phase -= Mathf.Floor(phase);
            float triangle = 1f - 4f * Mathf.Abs(phase - 0.5f);
            float square = phase < 0.5f ? 1f : -1f;
            low += (triangle * 0.7f + square * 0.3f - low) * a;
            float envelope = Mathf.Min(1f, t / 0.002f) * Mathf.Exp(-t * decay);
            mix.Music(start + i, low * envelope * gain, pan);
        }
    }

    private static void Pad(Mix mix, int start, int length, int[] chord, float gain)
    {
        float a = Alpha(1400f, mix.Rate);
        int attack = (int)(0.25f * mix.Rate), release = (int)(0.3f * mix.Rate);
        foreach (int midi in chord)
        {
            float frequency = Hz(midi);
            for (int voice = -1; voice <= 1; voice++)
            {
                float detuned = frequency * (1f + voice * 0.006f);
                float phase = (voice + 1) * 0.31f, low = 0f;
                for (int i = 0; i < length + release; i++)
                {
                    phase += detuned / mix.Rate;
                    phase -= Mathf.Floor(phase);
                    low += (phase * 2f - 1f - low) * a;
                    float envelope = Mathf.Min(1f, (float)i / attack);
                    if (i > length) envelope *= 1f - (float)(i - length) / release;
                    mix.Music(start + i, low * envelope * gain, voice * 0.5f);
                }
            }
        }
    }

    private static void Lead(Mix mix, int start, int length, int midi, float gain)
    {
        float frequency = Hz(midi);
        float phase = 0f, low = 0f;
        float a = Alpha(2600f, mix.Rate);
        int release = (int)(0.05f * mix.Rate);
        for (int i = 0; i < length + release; i++)
        {
            float t = (float)i / mix.Rate;
            float vibrato = t > 0.15f ? 1f + 0.004f * Mathf.Sin(TwoPi * 5.5f * t) : 1f;
            phase += frequency * vibrato / mix.Rate;
            phase -= Mathf.Floor(phase);
            float pulse = phase < 0.3f ? 1f : -1f;
            low += (pulse - low) * a;
            float envelope = Mathf.Min(1f, t / 0.008f) * (0.7f + 0.3f * Mathf.Exp(-t * 10f));
            if (i > length) envelope *= 1f - (float)(i - length) / release;
            mix.Music(start + i, low * envelope * gain, 0.1f);
        }
    }

    // ---------------------------------------------------------------- master

    // The music ducks under each kick (the party "pump"), then everything is gently limited.
    private static float[] Master(Mix mix, int duckEvery, float duckDepth, float drive)
    {
        var data = new float[mix.Length * 2];
        float peak = 0f;
        for (int i = 0; i < mix.Length; i++)
        {
            float sinceKick = (float)(i % duckEvery) / mix.Rate;
            float duck = 1f - duckDepth * Mathf.Exp(-sinceKick * 7f);
            float left = (float)Math.Tanh((mix.DrumL[i] + mix.MusicL[i] * duck) * drive);
            float right = (float)Math.Tanh((mix.DrumR[i] + mix.MusicR[i] * duck) * drive);
            data[i * 2] = left;
            data[i * 2 + 1] = right;
            peak = Mathf.Max(peak, Mathf.Max(Mathf.Abs(left), Mathf.Abs(right)));
        }
        float scale = peak > 0f ? 0.8f / peak : 1f;
        for (int i = 0; i < data.Length; i++) data[i] *= scale;
        return data;
    }
}
