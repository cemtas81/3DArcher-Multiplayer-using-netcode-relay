using StarterAssets;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class ClientMove : NetworkBehaviour
{
    [SerializeField] private PlayerInput playerInput;
    [SerializeField] private ThirdPersonController characterController;
    [SerializeField] private StarterAssetsInputs assetsInputs;
    [SerializeField] private TopDownCharacter character;
    [SerializeField] private IsometricCharacterController topDownMover;
    [SerializeField] private PlayerHealth health;

    private void Awake()
    {
        playerInput.enabled = false;
        assetsInputs.enabled = false;
        characterController.enabled = false;
        if (topDownMover != null)
        {
            topDownMover.enabled = false;
        }
        else
        {
            character.enabled = false;
        }
       
        health.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        // A bot's character is the server's: it moves and fights, but takes no mouse, keyboard or camera.
        var party = GetComponent<PartyPlayer>();
        if (IsOwner && party != null && party.IsBot)
        {
            health.enabled = true;
            characterController.enabled = true;
            assetsInputs.enabled = false;
        }
        else if (IsOwner)
        {
            playerInput.enabled = true;
            assetsInputs.enabled = true;
            health.enabled = true;

            // Hem server/host hem de client için enable et
            characterController.enabled = true;
            if (topDownMover != null)
            {
                topDownMover.enabled = true;
            }
            else
            {
                character.enabled = true;
            }
        }
        else
        {
            // Disable input processing for non-owned characters
            assetsInputs.enabled = false;
        }
    }
}