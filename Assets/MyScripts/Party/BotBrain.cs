using StarterAssets;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// A bot. It lives on the server only and plays its character through the same mover and bow a person uses:
/// it walks the arena's NavMesh, shoots balloons for power-ups, picks a fight with whoever is close and
/// in sight, and draws a straight shot when it can see them or an arc over cover when it cannot.
/// </summary>
[DisallowMultipleComponent]
public class BotBrain : MonoBehaviour
{
    public BotSkill Skill = BotSkill.Medium;

    /// <summary>A practice dummy: it never shoots, only stands at <see cref="Home"/> or paces across it.</summary>
    public bool Dummy;
    public bool Strolls;
    public Vector3 Home;

    // Tuning by skill: Rookie, Easy, Medium, Hard, Extreme.
    private static readonly float[] k_Reaction = { 1.8f, 1.2f, 0.8f, 0.55f, 0.3f };         // seconds before it reacts to a new target
    private static readonly float[] k_AimError = { 0.3f, 0.2f, 0.12f, 0.075f, 0.035f };     // miss radius, as a share of the distance
    private static readonly float[] k_Lead = { 0f, 0.25f, 0.5f, 0.7f, 0.9f };                // how much of the target's run it allows for
    private static readonly float[] k_PauseMin = { 2.8f, 2f, 1.3f, 0.85f, 0.35f };          // rest between shots (seconds)
    private static readonly float[] k_PauseMax = { 4.5f, 3.2f, 2.2f, 1.5f, 0.85f };
    private static readonly float[] k_DrawSlack = { 0.35f, 0.28f, 0.2f, 0.13f, 0.06f };     // how far off the right draw it may let go
    private static readonly float[] k_SightRange = { 22f, 26f, 32f, 38f, 46f };
    private static readonly float[] k_ArcChance = { 0f, 0.15f, 0.35f, 0.55f, 0.75f };       // tries an arc at someone behind cover
    private static readonly float[] k_StandStill = { 0.6f, 0.5f, 0.3f, 0.15f, 0.1f };      // stands to shoot instead of strafing
    private static readonly float[] k_MoveSpeed = { 0.6f, 0.75f, 0.9f, 1f, 1f };           // share of a person's running speed
    private static readonly float[] k_StraightDraw = { 0.35f, 0.5f, 0.7f, 0.85f, 1f };     // least draw for a straight shot (a harder draw hits harder)
    private static readonly float[] k_PerfectChance = { 0f, 0.1f, 0.25f, 0.4f, 0.6f };     // lets go right as a full draw is reached
    private static readonly bool[] k_Sprints = { false, false, true, true, true };
    private static readonly float[] k_DamageToPeople = { 0.5f, 0.65f, 0.8f, 0.9f, 1f };    // easier bots hit people less hard
    private static readonly float[] k_HillFocus = { 0.35f, 0.5f, 0.65f, 0.8f, 0.9f };      // King of the Hill: how often it plays for the hill
    private static readonly float[] k_DodgeChance = { 0f, 0.15f, 0.3f, 0.45f, 0.6f };      // dashes out from under a sealed arrow
    private static readonly float[] k_DodgeReaction = { 0.3f, 0.25f, 0.2f, 0.15f, 0.1f };  // seconds from the release to the dash

    /// <summary>How hard a bot of this skill hits a person, as a share of a normal hit.</summary>
    public static float DamageScale(BotSkill skill) => k_DamageToPeople[Mathf.Clamp((int)skill, 0, k_DamageToPeople.Length - 1)];

    private const float k_ThinkSeconds = 0.25f;
    private const float k_LevelGap = 1f;        // higher or lower than this (metres) is out of a straight shot's line
    private const float k_WaterLine = -3.2f;    // the match drowns anyone below -4
    private const float k_TurnSharpness = 10f;  // the same turn rate people get
    private const float k_KeepMin = 8f, k_KeepMax = 22f; // the distance it likes to fight at
    private const int k_SightMask = ~((1 << 2) | (1 << 14) | (1 << 15) | (1 << 16) | (1 << PartyLayers.ArrowTarget));

    private static readonly RaycastHit[] s_Hits = new RaycastHit[16];

    private ThirdPersonController mover;
    private StarterAssetsInputs input;
    private ArrowLauncher bow;
    private PlayerHealth health;
    private Animator animator;
    private IKControl ik;

    private NavMeshPath path;
    private Vector3[] corners = new Vector3[0];
    private int corner;
    private float nextThink, nextPlan, nextShotAt, reactionAt;
    private bool sprint;

    // What it is after.
    private PlayerHealth target;
    private bool targetSeen;
    private Vector3 targetLastSeen;
    private float targetLostAt;
    private Vector3 targetVelocity, targetLastPos;
    private IPowerUpTarget balloon;

    // The shot being drawn.
    private float drawGoal;
    private float drawOffset; // how far off the right draw for an arc it means to let go, chosen once per shot
    private bool aimsPerfect; // means to let go just as the draw is full (a perfect release); otherwise it holds on a moment
    private Vector3 aimError;
    private Vector3 aimPoint;

    // A sealed arrow on its way to it: when it dashes aside, and which way.
    private float dodgeAt = -1f;
    private Vector3 dodgeDir;

    private float strafeSide = 1f, strafeSwitchAt;
    private Vector3 stuckCheckPos;
    private float stuckCheckAt;
    private Vector3 moveDir;
    private Quaternion facing;

    private Vector3? faceTowards;
    private float strollSide = 1f;

    private bool wantsHill;
    private float hillMindUntil;

    private int S => Mathf.Clamp((int)Skill, 0, k_Reaction.Length - 1);

    private void Start()
    {
        mover = GetComponent<ThirdPersonController>();
        input = GetComponent<StarterAssetsInputs>();
        bow = GetComponent<ArrowLauncher>();
        health = GetComponent<PlayerHealth>();
        animator = GetComponent<Animator>();
        ik = GetComponent<IKControl>();
        path = new NavMeshPath();

        if (mover != null) mover.BotDriven = true;
        if (bow != null) bow.BotDriven = true;
        if (input != null) input.analogMovement = true; // so the length of the move sets the speed
        facing = transform.rotation;
        nextShotAt = Time.time + Random.Range(0.5f, 1.5f);
        stuckCheckPos = transform.position;
        stuckCheckAt = Time.time + 1.5f;
        ArrowProjectile.SealedLaunch += OnSealedLaunch;
    }

    private void OnDestroy() => ArrowProjectile.SealedLaunch -= OnSealedLaunch;

    // Server: a sealed arrow was let go at someone. If it is this bot, it may see it coming and dash aside, the way a
    // person would; too late to make it, it does not try.
    private void OnSealedLaunch(PlayerHealth target, Vector3 from, float eta)
    {
        if (target != health || Dummy || health.IsDead || mover == null || mover.DashCharge < 1f) return;
        float reaction = k_DodgeReaction[S] * Random.Range(0.8f, 1.25f);
        if (reaction >= eta - ArrowProjectile.DodgeLead || Random.value >= k_DodgeChance[S]) return; // too late to make it

        Vector3 away = Flat(transform.position - from).normalized;
        Vector3 side = new Vector3(away.z, 0f, -away.x);
        // Already running to one side: the dash goes on that way, so the two add up. Otherwise either way.
        float sideways = TryGetComponent(out CharacterController body) ? Vector3.Dot(Flat(body.velocity), side) : 0f;
        side *= Mathf.Abs(sideways) > 1f ? Mathf.Sign(sideways) : (Random.value < 0.5f ? 1f : -1f);
        if (DashBlocked(side)) side = -side;
        if (DashBlocked(side)) return;
        dodgeDir = side;
        dodgeAt = Time.time + reaction;
    }

    // A wall, a drop or the water that way: the walkable ground ends before a dash would.
    private bool DashBlocked(Vector3 direction) =>
        NavMesh.Raycast(transform.position, transform.position + direction * ThirdPersonController.DashDistance, out _, NavMesh.AllAreas);

    private void Update()
    {
        if (input == null || bow == null || health == null) return;

        if (health.IsDead || (PartyMatch.Instance != null && PartyMatch.Instance.Phase == MatchPhase.Ended))
        {
            Halt();
            return;
        }

        if (Dummy)
        {
            DummyUpdate();
            return;
        }

        if (dodgeAt >= 0f && Time.time >= dodgeAt)
        {
            dodgeAt = -1f;
            mover.TryDash(dodgeDir);
        }

        if (Time.time >= nextThink)
        {
            nextThink = Time.time + k_ThinkSeconds * Random.Range(0.8f, 1.2f);
            Think();
        }

        TrackTarget();
        FollowPath();
        Shoot();
        Face();
        Animate();
        CheckStuck();
    }

    private void Halt()
    {
        input.move = Vector2.zero;
        input.sprint = false;
        input.jump = false;
        moveDir = Vector3.zero;
        if (bow.isAiming) bow.BotCancel();
        Animate();
    }

    // ---------------------------------------------------------------- deciding

    private void Think()
    {
        PickTarget();
        if (Time.time >= nextPlan || corner >= corners.Length) Plan();
    }

    // The closest opponent it can see, kept for a while once chosen; one it cannot see counts as farther away.
    private void PickTarget()
    {
        PlayerHealth best = null;
        float bestScore = float.MaxValue;
        bool bestSeen = false;
        float range = k_SightRange[S];

        foreach (var other in PlayerHealth.All)
        {
            if (other == null || other == health || other.IsDead) continue;
            float distance = Vector3.Distance(other.transform.position, transform.position);
            if (distance > range) continue;

            bool seen = CanSee(other);
            float score = distance + (seen ? 0f : 14f) + (other == target ? -6f : 0f);
            score -= (1f - other.HealthValue / Mathf.Max(1f, other.MaxHealth)) * 8f; // finish off the hurt ones
            if (health.TryGetRecentAttacker(out ulong attacker) && PartyPlayer.IdOf(other) == attacker) score -= 8f;
            if (PartyMatch.Instance != null && PartyMatch.Instance.IsHill && PartyMatch.Instance.OnHill(other.transform.position)) score -= 6f; // knock them off it
            if (score < bestScore)
            {
                bestScore = score;
                best = other;
                bestSeen = seen;
            }
        }

        if (best != target)
        {
            target = best;
            targetLastPos = best != null ? best.transform.position : Vector3.zero;
            targetVelocity = Vector3.zero;
            reactionAt = Time.time + k_Reaction[S] * Random.Range(0.8f, 1.25f);
        }
        targetSeen = bestSeen;
        if (target != null && targetSeen)
        {
            targetLastSeen = target.transform.position;
            targetLostAt = Time.time;
        }

        // Nobody to fight in sight: a balloon with something in it is worth an arrow.
        balloon = null;
        if (target == null || !targetSeen) balloon = NearestBalloon();
    }

    private void Plan()
    {
        nextPlan = Time.time + Random.Range(0.8f, 1.6f);
        sprint = false;
        Vector3 me = transform.position;
        if (PlanHill(me)) return;

        if (target != null && targetSeen)
        {
            float distance = Flat(target.transform.position - me).magnitude;
            Vector3 away = Flat(me - target.transform.position).normalized;
            if (distance > k_KeepMax)
            {
                GoTo(target.transform.position); // close in
            }
            else if (distance < k_KeepMin)
            {
                GoTo(me + away * 7f + Side(away) * Random.Range(-3f, 3f)); // too close: back off
            }
            else
            {
                if (Time.time >= strafeSwitchAt)
                {
                    strafeSide = Random.value < 0.5f ? -1f : 1f;
                    strafeSwitchAt = Time.time + Random.Range(1.2f, 3f);
                }
                // Easy bots often stand still to shoot; better ones keep moving sideways.
                if (Random.value < k_StandStill[S]) Stop();
                else GoTo(me + Side(away) * strafeSide * Random.Range(3f, 6f));
            }
            return;
        }

        if (target != null && Time.time - targetLostAt < 4f)
        {
            GoTo(targetLastSeen); // after them, to where they were last seen
            return;
        }

        // A power-up balloon nearby that it cannot shoot from here: off to where it can.
        if (!BalloonLive)
        {
            IPowerUpTarget prize = NearestPrize(35f);
            if (prize != null && GoTo(ShootingSpot(prize)))
            {
                sprint = true;
                nextPlan = Time.time + 3f;
                return;
            }
        }

        // Go looking for a fight: towards the nearest opponent, wherever they are.
        PlayerHealth nearest = NearestOpponent();
        if (nearest != null && GoTo(nearest.transform.position + Random.insideUnitSphere * 6f))
        {
            sprint = Flat(nearest.transform.position - me).magnitude > 25f;
            nextPlan = Time.time + 2.5f;
            return;
        }

        Wander();
    }

    // King of the Hill: most of the time it plays for the hill and fights from inside it. Better bots go there more
    // often, and the best ones head for the next place just before the hill moves.
    private bool PlanHill(Vector3 me)
    {
        var match = PartyMatch.Instance;
        if (match == null || !match.IsHill || match.Phase != MatchPhase.Playing) return false;
        if (Time.time >= hillMindUntil)
        {
            wantsHill = Random.value < k_HillFocus[S];
            hillMindUntil = Time.time + Random.Range(6f, 12f);
        }
        if (!wantsHill) return false;

        var hill = match.Hill;
        float radius = match.HillRadius;
        Vector3 goal = S >= (int)BotSkill.Hard && match.HillMovesIn <= PartyMatch.HillWarning * 0.8f ? hill.Next : hill.Center;
        bool there = Flat(me - goal).magnitude < radius * 0.8f && Mathf.Abs(me.y - goal.y) < 2.5f;
        if (there)
        {
            // Stays inside, stepping from side to side; it shoots as it always does.
            if (Random.value < k_StandStill[S]) Stop();
            else GoTo(goal + Flat(Random.insideUnitSphere).normalized * Random.Range(0.5f, radius * 0.6f));
            nextPlan = Time.time + Random.Range(0.6f, 1.2f);
            return true;
        }

        // On the way there, someone too close comes first.
        bool fighting = target != null && targetSeen;
        if (fighting && Flat(target.transform.position - me).magnitude < k_KeepMin) return false;
        if (!GoTo(goal + Flat(Random.insideUnitSphere) * radius * 0.4f)) return false;
        sprint = !fighting || Flat(goal - me).magnitude > 15f;
        nextPlan = Time.time + 1.5f;
        return true;
    }

    private void Wander()
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            Vector3 point = transform.position + Random.insideUnitSphere * 25f;
            if (GoTo(point)) return;
        }
        Stop();
    }

    // ---------------------------------------------------------------- walking

    private bool GoTo(Vector3 point)
    {
        if (!NavMesh.SamplePosition(point, out NavMeshHit end, 4f, NavMesh.AllAreas)) return false;
        if (end.position.y < k_WaterLine) return false;
        if (!NavMesh.SamplePosition(transform.position, out NavMeshHit start, 3f, NavMesh.AllAreas)) return false;
        if (!NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, path)) return false;
        if (path.status != NavMeshPathStatus.PathComplete) return false;

        var found = path.corners;
        foreach (var c in found)
            if (c.y < k_WaterLine) return false; // the way runs through water

        corners = found;
        corner = found.Length > 1 ? 1 : found.Length;
        return true;
    }

    private void Stop()
    {
        corners = new Vector3[0];
        corner = 0;
    }

    private void FollowPath()
    {
        moveDir = Vector3.zero;
        while (corner < corners.Length)
        {
            Vector3 toCorner = Flat(corners[corner] - transform.position);
            if (toCorner.magnitude > 0.6f)
            {
                moveDir = toCorner.normalized;
                break;
            }
            corner++;
        }

        bool drawing = bow.isAiming;
        input.move = new Vector2(moveDir.x, moveDir.z) * k_MoveSpeed[S];
        input.sprint = sprint && k_Sprints[S] && !drawing && moveDir != Vector3.zero;
    }

    // Walking into a wall or a rock: hop, then take another way.
    private void CheckStuck()
    {
        if (Time.time < stuckCheckAt) return;
        bool trying = moveDir != Vector3.zero;
        float moved = Flat(transform.position - stuckCheckPos).magnitude;
        if (trying && moved < 0.4f)
        {
            input.jump = true;
            Wander();
        }
        stuckCheckPos = transform.position;
        stuckCheckAt = Time.time + 1.2f;
    }

    // ---------------------------------------------------------------- shooting

    private void TrackTarget()
    {
        if (target == null) return;
        Vector3 now = target.transform.position;
        if (Time.deltaTime > 0f)
        {
            Vector3 velocity = (now - targetLastPos) / Time.deltaTime;
            targetVelocity = Vector3.Lerp(targetVelocity, Vector3.ClampMagnitude(velocity, 15f), 1f - Mathf.Exp(-6f * Time.deltaTime));
        }
        targetLastPos = now;
    }

    private void Shoot()
    {
        bool allowed = PartyMatch.Instance == null || PartyMatch.Instance.ShootingAllowed;

        if (bow.isAiming)
        {
            Vector3? goal = CurrentAimPoint();
            if (goal == null || !allowed)
            {
                bow.BotCancel();
                nextShotAt = Time.time + 0.4f;
                return;
            }

            aimPoint = goal.Value;
            bow.BotAimAt(aimPoint);
            // An arc's carry is the draw: like a person easing the pull, it keeps it right for where the target is now.
            if (!bow.DrawingStraight && bow.ArcDrawTo(aimPoint + aimError, out float exact)) drawGoal = Mathf.Clamp01(exact + drawOffset);
            bool facingIt = Vector3.Angle(Flat(transform.forward), Flat(aimPoint - transform.position)) < 15f;
            bool waitOutPerfect = drawGoal >= 1f && !aimsPerfect && bow.PerfectOpen; // let go a moment late, as most do
            if (bow.DrawAmount >= drawGoal && facingIt && !waitOutPerfect)
            {
                bow.BotRelease(aimPoint + aimError, bow.DrawingStraight ? 1f : drawGoal);
                nextShotAt = Time.time + Random.Range(k_PauseMin[S], k_PauseMax[S]);
            }
            return;
        }

        if (!allowed || !bow.BowReady || Time.time < nextShotAt) return;

        if (target != null && Time.time >= reactionAt)
        {
            Vector3 chest = target.transform.position + Vector3.up * 1.2f;
            float distance = Flat(target.transform.position - transform.position).magnitude;
            bool level = Level(chest);
            if (targetSeen && level && distance <= bow.StraightReach * 0.9f)
            {
                BeginShot(straight: true, chest);
                return;
            }
            // Behind cover, or up on a ledge or down below it, where a level arrow cannot get: over the top.
            bool hidden = !targetSeen && Time.time - targetLostAt < 1.5f && distance > 6f;
            bool otherLevel = targetSeen && !level && distance > 3f;
            if ((hidden || otherLevel) && bow.ArcDrawTo(chest, out _))
            {
                float chance = hidden ? k_ArcChance[S] : Mathf.Lerp(k_ArcChance[S], 1f, 0.5f);
                if (Random.value < chance) BeginShot(straight: false, chest);
                else nextShotAt = Time.time + 0.6f;
                return;
            }
        }

        if (BalloonLive)
        {
            Vector3 point = balloon.AimPoint;
            if (Level(point)) BeginShot(straight: true, point);
            else if (bow.ArcDrawTo(point, out _)) BeginShot(straight: false, point); // it floats high: an arc goes up through it
            else nextShotAt = Time.time + 0.6f;
        }
    }

    // A straight arrow flies about level with the bow: a point much higher or lower than that takes an arc.
    private bool Level(Vector3 point) => Mathf.Abs(point.y - (transform.position.y + 1.2f)) < k_LevelGap;

    private void BeginShot(bool straight, Vector3 point)
    {
        float distance = Flat(point - transform.position).magnitude;
        float slack = k_DrawSlack[S];
        if (straight)
        {
            // Short of the draw it needs the arrow drops before it gets there; more is fine.
            drawGoal = Mathf.Clamp01(Mathf.Max(k_StraightDraw[S], Mathf.Max(0.15f, bow.StraightDrawFor(distance + 3f)) + Random.Range(0f, slack)));
        }
        else
        {
            bow.ArcDrawTo(point, out float exact);
            drawOffset = Random.Range(-slack, slack);
            drawGoal = Mathf.Clamp01(exact + drawOffset);
        }
        aimsPerfect = Random.value < k_PerfectChance[S];

        float miss = distance * k_AimError[S];
        if (straight)
        {
            aimError = new Vector3(Random.Range(-miss, miss), Random.Range(-miss, miss) * 0.5f, Random.Range(-miss, miss));
        }
        else
        {
            // An arc misses mostly to the side: how far it carries is already off by the draw.
            Vector3 along = Flat(point - transform.position).normalized;
            Vector3 side = new Vector3(along.z, 0f, -along.x);
            aimError = side * Random.Range(-miss, miss) + along * (Random.Range(-miss, miss) * 0.3f);
        }
        bow.BotBeginDraw(straight);
    }

    // Where to send the arrow now: ahead of a running opponent, or at a balloon. Null when there is no longer anything to shoot.
    private Vector3? CurrentAimPoint()
    {
        if (target != null && !target.IsDead)
        {
            if (bow.DrawingStraight && !targetSeen && Time.time - targetLostAt > 0.8f) return null; // gone behind cover
            Vector3 chest = target.transform.position + Vector3.up * 1.2f;
            if (PartyMatch.SealsOn) return chest; // a sealed arrow (straight or lobbed) follows the one under the line: aim at them
            Vector3 lead = Flat(targetVelocity) * FlightTime(chest) * k_Lead[S];
            return chest + lead;
        }
        if (BalloonLive) return balloon.AimPoint + balloon.Velocity * (FlightTime(balloon.AimPoint) * k_Lead[S]); // the rare ones fly fast
        return null;
    }

    // Roughly how long the arrow being drawn takes to get to a point.
    private float FlightTime(Vector3 point)
    {
        float distance = Vector3.Distance(point, transform.position);
        float speed = 20f * (bow.DrawingStraight ? Mathf.Lerp(1.2f, 2.2f, bow.DrawAmount) : Mathf.Lerp(1.1f, 1.6f, bow.DrawAmount));
        return distance * (bow.DrawingStraight ? 1f : 1.15f) / Mathf.Max(1f, speed);
    }

    private bool BalloonLive => Exists(balloon) && balloon.Content != PowerUpType.None;

    private static bool Exists(IPowerUpTarget thing) => thing is Object unityObject && unityObject != null;

    // ---------------------------------------------------------------- body

    // Towards the shot while drawing, otherwise the way it walks.
    private void Face()
    {
        Vector3 look = bow.isAiming ? Flat(aimPoint - transform.position) : moveDir;
        if (look.sqrMagnitude < 0.001f && faceTowards.HasValue) look = Flat(faceTowards.Value - transform.position);
        if (look.sqrMagnitude > 0.001f) facing = Quaternion.LookRotation(look.normalized);
        transform.rotation = Quaternion.Slerp(transform.rotation, facing, 1f - Mathf.Exp(-k_TurnSharpness * Time.deltaTime));
    }

    private void Animate()
    {
        if (animator != null)
        {
            bool walking = moveDir.sqrMagnitude > 0.01f;
            animator.SetBool("IsWalking", walking);
            animator.SetFloat("VelocityX", Vector3.Dot(moveDir, transform.right));
            animator.SetFloat("VelocityZ", Vector3.Dot(moveDir, transform.forward * 2f));
            animator.SetBool("Aiming", bow != null && bow.isAiming);
        }
        if (ik != null) ik.iKactive = bow != null && bow.isAiming;
    }

    // ---------------------------------------------------------------- practice dummy

    // Stands facing the nearest person, or paces 4 m either side of its spot, across their line of fire.
    private void DummyUpdate()
    {
        input.sprint = false;
        input.jump = false;
        if (bow.isAiming) bow.BotCancel();

        Transform person = NearestPerson();
        faceTowards = person != null ? person.position : (Vector3?)null;
        Vector3 toHome = Flat(Home - transform.position);
        moveDir = Vector3.zero;
        float speed = 0.45f;
        if (Strolls)
        {
            Vector3 across = person != null ? Side(Flat(person.position - Home).normalized) : Vector3.right;
            if (across.sqrMagnitude < 0.01f) across = Vector3.right;
            Vector3 to = Flat(Home + across * (strollSide * 4f) - transform.position);
            if (to.magnitude < 0.5f) strollSide = -strollSide;
            else moveDir = to.normalized;
        }
        else if (toHome.magnitude > 1.5f)
        {
            moveDir = toHome.normalized; // pushed off its spot: walk back
            speed = 0.6f;
        }
        input.move = new Vector2(moveDir.x, moveDir.z) * speed;
        Face();
        Animate();
    }

    private Transform NearestPerson()
    {
        Transform best = null;
        float bestDistance = float.MaxValue;
        foreach (var player in PartyPlayer.All)
        {
            if (player == null || player.IsBot) continue;
            float distance = Vector3.Distance(player.transform.position, transform.position);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = player.transform;
            }
        }
        return best;
    }

    // ---------------------------------------------------------------- looking around

    private bool CanSee(PlayerHealth other)
    {
        Vector3 from = transform.position + Vector3.up * 1.5f;
        Vector3 to = other.transform.position + Vector3.up * 1.2f;
        return LineClear(from, to, other.transform);
    }

    private bool LineClear(Vector3 from, Vector3 to, Transform goal)
    {
        Vector3 line = to - from;
        float length = line.magnitude;
        if (length < 0.01f) return true;
        int count = Physics.RaycastNonAlloc(from, line / length, s_Hits, length, k_SightMask, QueryTriggerInteraction.Ignore);
        float nearestBlock = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            Transform struck = s_Hits[i].transform;
            if (struck.IsChildOf(transform)) continue;
            if (goal != null && struck.IsChildOf(goal)) continue;
            if (s_Hits[i].collider.GetComponentInParent<PlayerHealth>() != null) continue; // someone else's limbs
            nearestBlock = Mathf.Min(nearestBlock, s_Hits[i].distance);
        }
        return nearestBlock >= length - 0.3f;
    }

    // The nearest balloon with something in it, seen or not (a place to go).
    private IPowerUpTarget NearestPrize(float within)
    {
        IPowerUpTarget best = null;
        float bestDistance = within;
        foreach (var candidate in PowerUpTargets.All)
        {
            if (!Exists(candidate) || candidate.Content == PowerUpType.None) continue;
            float distance = Flat(candidate.AimPoint - transform.position).magnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best;
    }

    // Open ground about 11 m from under the balloon, on this side: close enough to hit it, far enough to see it.
    private Vector3 ShootingSpot(IPowerUpTarget prize)
    {
        Vector3 under = prize.AimPoint;
        Vector3 away = Flat(transform.position - under);
        away = away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward;
        Vector3 spot = under + away * 11f;
        if (Physics.Raycast(spot + Vector3.up * 10f, Vector3.down, out RaycastHit ground, 40f, PartyCombat.StaticMask, QueryTriggerInteraction.Ignore))
            spot = ground.point;
        return spot;
    }

    // The nearest balloon with something in it that it can shoot from where it stands.
    private IPowerUpTarget NearestBalloon()
    {
        IPowerUpTarget best = null;
        float bestDistance = 28f;
        Vector3 eye = transform.position + Vector3.up * 1.5f;
        foreach (var candidate in PowerUpTargets.All)
        {
            if (!Exists(candidate) || candidate.Content == PowerUpType.None) continue;
            Vector3 point = candidate.AimPoint;
            float distance = Vector3.Distance(point, eye);
            if (distance < 5f || distance > bestDistance) continue;
            if (!LineClear(eye, point, candidate.transform)) continue;
            bestDistance = distance;
            best = candidate;
        }
        return best;
    }

    private PlayerHealth NearestOpponent()
    {
        PlayerHealth best = null;
        float bestDistance = float.MaxValue;
        foreach (var other in PlayerHealth.All)
        {
            if (other == null || other == health || other.IsDead) continue;
            float distance = Vector3.Distance(other.transform.position, transform.position);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = other;
            }
        }
        return best;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    private static Vector3 Side(Vector3 forward) => new Vector3(forward.z, 0f, -forward.x);
}
