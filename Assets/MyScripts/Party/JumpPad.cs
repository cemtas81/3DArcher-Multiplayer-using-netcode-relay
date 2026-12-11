using System.Collections.Generic;
using StarterAssets;
using UnityEngine;

/// <summary>
/// Step on it and it throws you high into the air towards where it points. Each player's own peer
/// launches them (movement belongs to the owner); every peer plays the effect when anyone uses it.
/// </summary>
public class JumpPad : MonoBehaviour
{
    [SerializeField] private float upSpeed = 15f;
    [SerializeField] private float forwardSpeed = 8f;
    [SerializeField] private float radius = 1.1f;

    private readonly Dictionary<PlayerHealth, float> lastUse = new Dictionary<PlayerHealth, float>();
    private Transform chevrons;
    private Renderer glowRenderer;
    private float flash;

    private void Start()
    {
        Build();
    }

    private void Update()
    {
        if (chevrons != null)
        {
            chevrons.localPosition = new Vector3(0f, 0.25f + Mathf.Repeat(Time.time * 0.8f, 0.6f), 0f);
            flash = Mathf.MoveTowards(flash, 0f, Time.deltaTime * 3f);
            Color color = new Color(0.35f, 1f, 0.55f);
            PartyLook.Paint(glowRenderer, color, color * (1.5f + flash * 4f + Mathf.Sin(Time.time * 4f) * 0.4f));
        }

        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead) continue;
            Vector3 offset = player.transform.position - transform.position;
            if (offset.y < -0.4f || offset.y > 1.2f) continue;
            offset.y = 0f;
            if (offset.sqrMagnitude > radius * radius) continue;
            if (lastUse.TryGetValue(player, out float when) && Time.time - when < 0.9f) continue;

            lastUse[player] = Time.time;
            flash = 1f;
            PartyFx.Jump(transform.position + Vector3.up * 0.2f);
            PartyAudio.Play(PartyAudio.Sound.Jump, transform.position, player.IsOwner ? 1f : 0.6f);

            if (player.IsOwner && player.TryGetComponent(out ThirdPersonController mover))
            {
                Vector3 forward = transform.forward;
                forward.y = 0f;
                mover.AddImpulse(forward.normalized * forwardSpeed + Vector3.up * upSpeed);
            }
        }
    }

    private void Build()
    {
        var root = new GameObject("JumpPadVisual").transform;
        root.SetParent(transform, false);
        PartyLook.Primitive(PrimitiveType.Cylinder, root, new Vector3(0f, 0.08f, 0f), new Vector3(2.3f, 0.08f, 2.3f), PartyLook.Lit, new Color(0.2f, 0.22f, 0.24f));
        glowRenderer = PartyLook.Primitive(PrimitiveType.Cylinder, root, new Vector3(0f, 0.13f, 0f), new Vector3(1.8f, 0.05f, 1.8f), PartyLook.Glow, Color.green).GetComponent<Renderer>();

        chevrons = new GameObject("Chevrons").transform;
        chevrons.SetParent(root, false);
        for (int i = 0; i < 2; i++)
        {
            foreach (float side in new[] { -1f, 1f })
            {
                var bar = PartyLook.Primitive(PrimitiveType.Cube, chevrons, new Vector3(side * 0.22f, i * 0.35f, 0.15f), new Vector3(0.55f, 0.08f, 0.12f),
                    PartyLook.Glow, new Color(0.35f, 1f, 0.55f), new Color(0.35f, 1f, 0.55f) * 2f);
                bar.transform.localRotation = Quaternion.Euler(-35f, 0f, side * -30f);
            }
        }
        PartyLook.PointLight(root, new Vector3(0f, 0.8f, 0f), new Color(0.35f, 1f, 0.55f), 4f, 1.5f);
    }
}
