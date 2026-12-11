using UnityEngine;

public class IKControl : MonoBehaviour
{
    [SerializeField] public GameObject target;
    [SerializeField] public GameObject targetToLook;
    [SerializeField] public GameObject targetToLook2;
    [SerializeField] private AvatarIKGoal goal;
    [SerializeField] private AvatarIKGoal goal2;
    public bool iKactive;
    [SerializeField] private Animator anim;
    [SerializeField, Tooltip("How quickly the arm rises to the aim and drops back (per second). Higher is snappier.")]
    private float blendSharpness = 12f;
    private float weight; // eased towards 1 while aiming, 0 otherwise, so the arm does not jump

    private void OnAnimatorIK()
    {
        weight = Mathf.Lerp(weight, iKactive ? 1f : 0f, 1f - Mathf.Exp(-blendSharpness * Time.deltaTime));
        if (weight > 0.01f)
        {
            anim.SetIKPositionWeight(goal, weight);
            anim.SetIKPositionWeight(goal2, -3f);
            anim.SetLookAtWeight(weight);
            anim.SetIKPosition(goal, target.transform.position);
            anim.SetIKPosition(goal2, targetToLook2.transform.position);
            anim.SetLookAtPosition(targetToLook.transform.position);
            anim.SetIKRotationWeight(goal2, -3);
            anim.SetIKRotation(goal2, targetToLook2.transform.rotation);
        }
        // Uncommented code to reset IK weights when not active.
        else
        {
            weight = 0f;
            anim.SetLookAtWeight(0);
            anim.SetIKPositionWeight(goal, 0);
            anim.SetIKRotationWeight(goal, 0);
            anim.SetIKPositionWeight(goal2, 0);
            anim.SetIKRotationWeight(goal2, 0);
        }
    }
}

