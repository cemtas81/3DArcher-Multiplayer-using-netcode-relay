using UnityEngine;

public class TrajectoryPredictor : MonoBehaviour
{
    [Header("Trajectory Settings")]
    [SerializeField] private int maxPoints = 50;
    [SerializeField] private float timeStep = 0.1f;
    [SerializeField] private float maxTime = 5f;
    [SerializeField] private LayerMask layerMask=0; // Layers to consider for collision
    private Vector3[] pointBuffer = new Vector3[64];
    /// <summary>
    /// Predicts and draws the trajectory path using physics calculations
    /// </summary>
    /// <param name="startPosition">Starting position of the projectile</param>
    /// <param name="velocity">Initial velocity vector</param>
    /// <param name="lineRenderer">LineRenderer to draw the trajectory</param>
    /// <param name="points">Number of points to calculate</param>
    /// <param name="timeStep">Time step between calculations</param>
    /// <param name="gravityMultiplier">Multiplier for gravity to adjust curve</param>
    /// <param name="throughPeople">The arrow goes through people (a giant or a piercing one): the line does too.</param>
    public void PredictTrajectory(Vector3 startPosition, Vector3 velocity, LineRenderer lineRenderer, int points, float timeStep, float gravityMultiplier = 1f, bool throughPeople = false)
    {
        if (points < 2) points = 2;
        if (pointBuffer.Length < points) pointBuffer = new Vector3[points];

        // Apply gravity multiplier to create custom curvature
        Vector3 customGravity = Physics.gravity * gravityMultiplier;
        int count = 0;

        for (int i = 0; i < points; i++)
        {
            float time = i * timeStep;
            if (time > maxTime) break;

            // position = initial_position + velocity * time + 0.5 * gravity * time^2
            Vector3 position = startPosition + velocity * time + 0.5f * customGravity * time * time;

            if (i > 0)
            {
                // Ground (y = 0): end the line exactly on it
                if (position.y <= 0)
                {
                    float groundTime = CalculateGroundIntersectionTime(startPosition, velocity, customGravity);
                    if (groundTime > 0)
                    {
                        position = startPosition + velocity * groundTime + 0.5f * customGravity * groundTime * groundTime;
                        position.y = 0;
                    }
                    pointBuffer[count++] = position;
                    break;
                }

                // Obstacle: end the line at the hit point
                if (CheckTrajectoryCollision(pointBuffer[count - 1], position, throughPeople, out Vector3 hitPoint))
                {
                    pointBuffer[count++] = hitPoint;
                    break;
                }
            }

            pointBuffer[count++] = position;
        }

        // The buffer is reused every frame; only the first 'count' points are shown.
        lineRenderer.positionCount = count;
        lineRenderer.SetPositions(pointBuffer);
    }
    
    /// <summary>
    /// Original method for backward compatibility
    /// </summary>
    public void PredictTrajectory(Vector3 startPosition, Vector3 velocity, LineRenderer lineRenderer, int points, float timeStep)
    {
        PredictTrajectory(startPosition, velocity, lineRenderer, points, timeStep, 1f);
    }
    
    /// <summary>
    /// Calculates the exact time when the projectile hits the ground (y = 0)
    /// </summary>
    private float CalculateGroundIntersectionTime(Vector3 startPosition, Vector3 velocity, Vector3 gravity)
    {
        // Solve quadratic equation: y = y0 + vy*t + 0.5*g*t^2 = 0
        // 0.5*g*t^2 + vy*t + y0 = 0
        float a = 0.5f * gravity.y;
        float b = velocity.y;
        float c = startPosition.y;
        
        // Quadratic formula: t = (-b ± sqrt(b^2 - 4ac)) / 2a
        float discriminant = b * b - 4 * a * c;
        
        if (discriminant < 0)
            return -1; // No intersection
        
        float sqrtDiscriminant = Mathf.Sqrt(discriminant);
        float t1 = (-b + sqrtDiscriminant) / (2 * a);
        float t2 = (-b - sqrtDiscriminant) / (2 * a);
        
        // Return the positive time that's not the starting time
        if (t1 > 0.01f && t2 > 0.01f)
            return Mathf.Min(t1, t2);
        else if (t1 > 0.01f)
            return t1;
        else if (t2 > 0.01f)
            return t2;
        
        return -1;
    }
    
    /// <summary>
    /// Original method for backward compatibility
    /// </summary>
    private float CalculateGroundIntersectionTime(Vector3 startPosition, Vector3 velocity)
    {
        return CalculateGroundIntersectionTime(startPosition, velocity, Physics.gravity);
    }
    
    /// <summary>
    /// Checks for collision along the trajectory path
    /// </summary>
    private bool CheckTrajectoryCollision(Vector3 start, Vector3 end, bool throughPeople, out Vector3 hitPoint)
    {
        hitPoint = end;
        
        Vector3 direction = end - start;
        float distance = direction.magnitude;
        
        if (distance < 0.01f)
            return false;
        
        direction = direction.normalized;
        
        // Raycast between trajectory points: the nearest solid thing, not a projectile or a trigger (nor a person,
        // for an arrow that goes through people).
        int count = Physics.RaycastNonAlloc(start, direction, s_Hits, distance, layerMask);
        float nearest = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Collider struck = s_Hits[i].collider;
            if (struck.isTrigger || struck.GetComponent<ArrowFollowTrajectory>() != null) continue;
            if (throughPeople && struck.GetComponentInParent<PlayerHealth>() != null) continue;
            if (s_Hits[i].distance >= nearest) continue;
            nearest = s_Hits[i].distance;
            hitPoint = s_Hits[i].point;
        }
        return nearest < float.MaxValue;
    }

    private static readonly RaycastHit[] s_Hits = new RaycastHit[16];
    
    /// <summary>
    /// Simulates the complete trajectory and returns the landing position
    /// </summary>
    /// <param name="startPosition">Starting position</param>
    /// <param name="velocity">Initial velocity</param>
    /// <returns>Final landing position</returns>
    public Vector3 SimulateTrajectory(Vector3 startPosition, Vector3 velocity)
    {
        Vector3 currentPosition = startPosition;
        float currentTime = 0f;
        
        while (currentTime < maxTime)
        {
            currentTime += timeStep;
            
            // Calculate position at current time
            Vector3 displacement = velocity * currentTime + 0.5f * Physics.gravity * currentTime * currentTime;
            Vector3 newPosition = startPosition + displacement;
            
            // Check for ground collision
            if (newPosition.y <= 0)
            {
                float groundTime = CalculateGroundIntersectionTime(startPosition, velocity);
                if (groundTime > 0)
                {
                    Vector3 groundPoint = startPosition + velocity * groundTime + 0.5f * Physics.gravity * groundTime * groundTime;
                    groundPoint.y = 0;
                    return groundPoint;
                }
                return newPosition;
            }
            
            // Check for obstacle collision
            if (CheckTrajectoryCollision(currentPosition, newPosition, false, out Vector3 hitPoint))
            {
                return hitPoint;
            }
            
            currentPosition = newPosition;
        }
        
        return currentPosition;
    }
}