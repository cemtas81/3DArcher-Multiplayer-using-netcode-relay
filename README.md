# 3DArcher — Multiplayer Isometric Archer

Online isometric archery shooter built with **Unity 6** and **Netcode for GameObjects**. Players host or join a session through **Unity Relay / Lobby**, pick a character and fight with physically simulated arrows aimed through a ballistic trajectory preview.

## Highlights

- **Server-side projectile simulation** — arrows are simulated on the host; clients render a separate visual that is interpolated toward the networked position for smooth flight.
- **Ballistic aiming** — live trajectory preview and IK-driven bow aiming.
- **Networked object pooling** — arrows are recycled through a pooled `INetworkPrefabInstanceHandler` instead of being spawned and destroyed on every shot.
- **Networked health** — health is a server-written `NetworkVariable` synced to all clients, with ragdoll on death.
- **Session flow** — Relay, Lobby and Matchmaker, character select, spawn points, Addressables.

## Tech

Unity 6000.3 · C# · Netcode for GameObjects 2.8 · Unity Multiplayer Services (Relay, Lobby, Matchmaker) · Addressables · Input System · Cinemachine · DOTween

## Project layout

| Path | Contents |
|---|---|
| `Assets/MyScripts/` | **My gameplay and networking code** — multiplayer, projectiles, health, character controllers |
| Other folders under `Assets/` | Third-party packages, art and adapted samples (Kinematic Character Controller, NetcodePlus, Projectile Curve Visualizer, Master Stylized Projectiles, art packs) |

## Known issues / next steps

- `PlayerHealth.DamageServerRpc` accepts calls from any client (`RequireOwnership = false`); damage should only come from the server-side projectile hit.
- Pooled projectiles keep their `hitTargets` list between uses; it should be cleared when a projectile is spawned again.
- Death can be triggered from several paths (server, `NetworkVariable` callback, ClientRpc); it should be driven by the `NetworkVariable` alone.

## Running

Open the project with Unity 6000.3.6f1. Use Multiplayer Play Mode to run a host and clients locally; Relay and Lobby need the project linked to a Unity Cloud project.
