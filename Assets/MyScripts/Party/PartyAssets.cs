using UnityEngine;

/// <summary>
/// The effect prefabs the party mode uses, kept in Resources so any script can reach them.
/// Every field may be empty: the code falls back to generated particles.
/// </summary>
[CreateAssetMenu(menuName = "Party/Party Assets", fileName = "PartyAssets")]
public class PartyAssets : ScriptableObject
{
    public GameObject explosion;
    public GameObject fireLoop;
    public GameObject iceHit;
    public GameObject lightningHit;
    public GameObject smoke;
    public GameObject pickupHit;
    public GameObject teleportHit;
    public GameObject windHit;
    public GameObject arrowHit;

    [Header("UI")]
    public TMPro.TMP_FontAsset font;

    [Header("Props")]
    public Material litMaterial;   // URP Lit, coloured per object
    public Material glowMaterial;  // URP Lit with emission, coloured per object
    public GameObject barrelModel;
    public GameObject rockModel;
    public GameObject crateModel;
    public GameObject beamModel;

    [Header("Characters")]
    public GameObject[] characters; // the player prefabs, in the order of Characters.Names

    private static PartyAssets s_Instance;
    private static bool s_Loaded;

    public static PartyAssets Instance
    {
        get
        {
            if (!s_Loaded)
            {
                s_Instance = Resources.Load<PartyAssets>("PartyAssets");
                s_Loaded = true;
            }
            return s_Instance;
        }
    }
}
