using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// The player's options: language, volume, display and graphics. Kept in PlayerPrefs, applied when the
/// game starts and again whenever one changes.
/// </summary>
public static class GameSettings
{
    private const string k_Prefix = "settings.";

    public const float DefaultMasterVolume = 1f;
    public const float DefaultEffectsVolume = 0.8f;
    public const float DefaultMusicVolume = 0.6f;
    public const int DefaultQuality = 2;

    public static readonly string[] QualityNames = { "Low", "Medium", "High" };
    public static readonly string[] DisplayModeNames = { "Fullscreen", "Exclusive fullscreen", "Windowed" };
    private static readonly FullScreenMode[] s_DisplayModes = { FullScreenMode.FullScreenWindow, FullScreenMode.ExclusiveFullScreen, FullScreenMode.Windowed };

    public static float MasterVolume { get; private set; } = DefaultMasterVolume;
    public static float EffectsVolume { get; private set; } = DefaultEffectsVolume;
    public static float MusicVolume { get; private set; } = DefaultMusicVolume;
    public static int Quality { get; private set; } = DefaultQuality;

    /// <summary>The archer the player plays as (see <see cref="Characters"/>). Not touched by Reset.</summary>
    public static int Character { get; private set; }
    public static bool VSync { get; private set; } = true;
    /// <summary>Sealed arrows: the hit is decided when the bow is let go (see ArrowShot). The host's choice is the match's.</summary>
    public static bool SealedArrows { get; private set; } = true;
    public static int DisplayMode { get; private set; }
    public static Vector2Int Resolution { get; private set; }

    /// <summary>Raised after any option changes.</summary>
    public static event Action Changed;

    private static RenderPipelineAsset s_AuthoredPipeline;
    private static UniversalRenderPipelineAsset s_Tuned;
    private static int s_AuthoredVSync;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Boot()
    {
        // What the project ships with, put back on quit so a play session in the editor leaves no trace.
        s_AuthoredPipeline = QualitySettings.renderPipeline;
        s_AuthoredVSync = QualitySettings.vSyncCount;
        Application.quitting -= RestoreAuthored;
        Application.quitting += RestoreAuthored;

        MasterVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(k_Prefix + "master", DefaultMasterVolume));
        EffectsVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(k_Prefix + "effects", DefaultEffectsVolume));
        MusicVolume = Mathf.Clamp01(PlayerPrefs.GetFloat(k_Prefix + "music", DefaultMusicVolume));
        Quality = Mathf.Clamp(PlayerPrefs.GetInt(k_Prefix + "quality", DefaultQuality), 0, QualityNames.Length - 1);
        VSync = PlayerPrefs.GetInt(k_Prefix + "vsync", 1) == 1;
        SealedArrows = PlayerPrefs.GetInt(k_Prefix + "sealed", 1) == 1;
        Character = Characters.Clamp(PlayerPrefs.GetInt(k_Prefix + "character", 0));
        Loc.SetLanguage((GameLanguage)PlayerPrefs.GetInt(k_Prefix + "language", (int)Loc.SystemDefault));

        // The screen stays as the game was launched until the player picks something.
        DisplayMode = ModeIndex(Screen.fullScreenMode);
        Resolution = new Vector2Int(Screen.width, Screen.height);
        if (PlayerPrefs.HasKey(k_Prefix + "width"))
        {
            DisplayMode = Mathf.Clamp(PlayerPrefs.GetInt(k_Prefix + "mode", 0), 0, s_DisplayModes.Length - 1);
            Resolution = new Vector2Int(PlayerPrefs.GetInt(k_Prefix + "width"), PlayerPrefs.GetInt(k_Prefix + "height"));
            ApplyDisplay();
        }

        ApplyAudio();
        ApplyGraphics();
    }

    // ---------------------------------------------------------------- setters

    public static void SetLanguage(GameLanguage language)
    {
        PlayerPrefs.SetInt(k_Prefix + "language", (int)language);
        Loc.SetLanguage(language);
        Saved();
    }

    public static void SetMasterVolume(float value)
    {
        MasterVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(k_Prefix + "master", MasterVolume);
        ApplyAudio();
        Saved();
    }

    public static void SetEffectsVolume(float value)
    {
        EffectsVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(k_Prefix + "effects", EffectsVolume);
        ApplyAudio();
        Saved();
    }

    public static void SetMusicVolume(float value)
    {
        MusicVolume = Mathf.Clamp01(value);
        PlayerPrefs.SetFloat(k_Prefix + "music", MusicVolume);
        ApplyAudio();
        Saved();
    }

    public static void SetCharacter(int model)
    {
        Character = Characters.Clamp(model);
        PlayerPrefs.SetInt(k_Prefix + "character", Character);
        Saved();
    }

    public static void SetQuality(int level)
    {
        Quality = Mathf.Clamp(level, 0, QualityNames.Length - 1);
        PlayerPrefs.SetInt(k_Prefix + "quality", Quality);
        ApplyGraphics();
        Saved();
    }

    public static void SetSealedArrows(bool on)
    {
        SealedArrows = on;
        PlayerPrefs.SetInt(k_Prefix + "sealed", on ? 1 : 0);
        Saved();
    }

    public static void SetVSync(bool on)
    {
        VSync = on;
        PlayerPrefs.SetInt(k_Prefix + "vsync", on ? 1 : 0);
        ApplyGraphics();
        Saved();
    }

    public static void SetDisplay(int mode, Vector2Int resolution)
    {
        DisplayMode = Mathf.Clamp(mode, 0, s_DisplayModes.Length - 1);
        Resolution = resolution;
        PlayerPrefs.SetInt(k_Prefix + "mode", DisplayMode);
        PlayerPrefs.SetInt(k_Prefix + "width", resolution.x);
        PlayerPrefs.SetInt(k_Prefix + "height", resolution.y);
        ApplyDisplay();
        Saved();
    }

    /// <summary>Back to the defaults for sound and graphics. Language and screen size stay as they are.</summary>
    public static void ResetToDefaults()
    {
        MasterVolume = DefaultMasterVolume;
        EffectsVolume = DefaultEffectsVolume;
        MusicVolume = DefaultMusicVolume;
        Quality = DefaultQuality;
        VSync = true;
        SealedArrows = true;
        PlayerPrefs.SetInt(k_Prefix + "sealed", 1);
        PlayerPrefs.SetFloat(k_Prefix + "master", MasterVolume);
        PlayerPrefs.SetFloat(k_Prefix + "effects", EffectsVolume);
        PlayerPrefs.SetFloat(k_Prefix + "music", MusicVolume);
        PlayerPrefs.SetInt(k_Prefix + "quality", Quality);
        PlayerPrefs.SetInt(k_Prefix + "vsync", 1);
        ApplyAudio();
        ApplyGraphics();
        Saved();
    }

    // ---------------------------------------------------------------- screen

    /// <summary>The sizes the monitor offers, smallest first, with the current size always among them.</summary>
    public static List<Vector2Int> Resolutions()
    {
        var list = new List<Vector2Int>();
        foreach (var r in Screen.resolutions)
        {
            var size = new Vector2Int(r.width, r.height);
            if (size.x >= 800 && !list.Contains(size)) list.Add(size);
        }
        if (!list.Contains(Resolution)) list.Add(Resolution);
        list.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
        return list;
    }

    private static int ModeIndex(FullScreenMode mode)
    {
        if (mode == FullScreenMode.MaximizedWindow) mode = FullScreenMode.Windowed;
        int index = Array.IndexOf(s_DisplayModes, mode);
        return index < 0 ? 0 : index;
    }

    // ---------------------------------------------------------------- apply

    private static void Saved()
    {
        PlayerPrefs.Save();
        Changed?.Invoke();
    }

    private static void ApplyAudio()
    {
        AudioListener.volume = MasterVolume;
        PartyAudio.Volume = EffectsVolume;
        GameMusic.Volume = MusicVolume;
    }

    private static void ApplyDisplay()
    {
        if (Resolution.x < 320 || Resolution.y < 240) return;
        Screen.SetResolution(Resolution.x, Resolution.y, s_DisplayModes[DisplayMode]);
    }

    private static void ApplyGraphics()
    {
        QualitySettings.vSyncCount = VSync ? 1 : 0;

        var authored = (s_AuthoredPipeline != null ? s_AuthoredPipeline : GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
        if (authored == null) return;
        if (Quality >= QualityNames.Length - 1)
        {
            if (QualitySettings.renderPipeline != s_AuthoredPipeline) QualitySettings.renderPipeline = s_AuthoredPipeline;
            return;
        }

        // Lower settings run on a copy, so the project's own pipeline asset is never changed.
        if (s_Tuned == null)
        {
            s_Tuned = UnityEngine.Object.Instantiate(authored);
            s_Tuned.name = authored.name + " (tuned)";
            s_Tuned.hideFlags = HideFlags.DontSave;
        }
        bool low = Quality == 0;
        s_Tuned.renderScale = low ? 0.7f : 0.85f;
        s_Tuned.shadowDistance = Mathf.Min(authored.shadowDistance, low ? 20f : 30f);
        s_Tuned.msaaSampleCount = low ? 1 : Mathf.Min(authored.msaaSampleCount, 2);
        if (QualitySettings.renderPipeline != s_Tuned) QualitySettings.renderPipeline = s_Tuned;
    }

    private static void RestoreAuthored()
    {
        QualitySettings.renderPipeline = s_AuthoredPipeline;
        QualitySettings.vSyncCount = s_AuthoredVSync;
        if (s_Tuned != null) UnityEngine.Object.Destroy(s_Tuned);
        s_Tuned = null;
    }
}
