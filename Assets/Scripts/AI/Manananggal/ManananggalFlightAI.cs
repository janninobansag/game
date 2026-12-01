using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Flies the Manananggal's upper body while keeping its legs/root grounded, and flaps its wings.
/// Attach this component to the root of the Manananggal model.
/// </summary>
[DisallowMultipleComponent]
public sealed class ManananggalFlightAI : MonoBehaviour
{
    private static readonly float[] AvoidanceAngles = { 45f, 90f, 135f, -45f, -90f, -135f };

    [Header("Flying Body")]
    [SerializeField, Tooltip("Only this child moves in flight. The root and legs stay anchored. Auto-finds 'manananggal body'.")]
    private Transform bodyToFly;
    [SerializeField, Tooltip("Humanoid controller with idle and walking states. The original legs use idle; the flying body uses walking.")]
    private RuntimeAnimatorController animationController;
    [SerializeField, Min(0.1f)] private float flightSpeed = 4f;
    [SerializeField, Min(1f)] private float turnSpeed = 120f;
    [SerializeField, Min(0f)] private float minFlightHeight = 1.3f;
    [SerializeField, Min(0f)] private float maxFlightHeight = 1.8f;

    [Header("Random Roaming")]
    [SerializeField, Min(1f)] private float patrolRadius = 14f;
    [SerializeField, Min(0.1f)] private float waypointReachDistance = 1.5f;
    [SerializeField, Min(0.1f)] private float minWaypointPause = 0.25f;
    [SerializeField, Min(0.1f)] private float maxWaypointPause = 1f;

    [Header("Collider Avoidance")]
    [SerializeField] private LayerMask obstacleLayers = ~0;
    [SerializeField, Min(0.1f)] private float clearanceRadius = 0.9f;
    [SerializeField, Min(0.1f)] private float obstacleLookAhead = 2f;
    [SerializeField, Range(1, 40)] private int waypointAttempts = 24;

    [Header("Flight Motion")]
    [SerializeField, Min(0f)] private float bodyBobHeight = 0.25f;
    [SerializeField, Min(0f)] private float bodyBobFrequency = 1.2f;

    [Header("Wing Flapping")]
    [SerializeField, Tooltip("The imported FBX has wing transforms named 'wing 1' and 'wing2'. Assign them here if auto-detection does not find them.")]
    private Transform wing1;
    [SerializeField] private Transform wing2;
    [SerializeField] private Vector3 flapAxis = Vector3.forward;
    [SerializeField, Min(0f)] private float flapAngle = 35f;
    [SerializeField, Min(0.1f)] private float flapFrequency = 2.4f;
    [SerializeField] private float wing1Direction = 1f;
    [SerializeField] private float wing2Direction = -1f;

    private Transform flightMover;
    private Animator legsAnimator;
    private Animator flyingAnimator;
    private bool independentAnimations;
    private Vector3 bodyVisualOffset;
    private readonly List<Transform> sourceRigBones = new List<Transform>();
    private readonly List<Transform> flyingRigBones = new List<Transform>();
    private Vector3 patrolCentre;
    private Vector3 patrolDestination;
    private Quaternion wing1RestRotation;
    private Quaternion wing2RestRotation;
    private float bobPhase;
    private float flapPhase;
    private float nextWaypointTime;
    private bool hasWaypoint;
    private int avoidanceSide = 1;
    private readonly RaycastHit[] castHits = new RaycastHit[64];
    private readonly Collider[] overlapHits = new Collider[64];

    private void OnValidate()
    {
        minFlightHeight = Mathf.Max(0f, minFlightHeight);
        maxFlightHeight = Mathf.Max(minFlightHeight, maxFlightHeight);
    }

    private void Awake()
    {
        patrolCentre = transform.position;
        FindBodyTransform();
        if (bodyToFly == null || bodyToFly == transform)
        {
            Debug.LogError("ManananggalFlightAI needs a child named 'manananggal body'. Assign Body To Fly in the Inspector; the root is kept still so the legs remain grounded.", this);
            enabled = false;
            return;
        }

        SetupFlyingBody();

        bobPhase = Random.Range(0f, Mathf.PI * 2f);
        flapPhase = Random.Range(0f, Mathf.PI * 2f);

        FindWingTransforms();
        AttachWingToBody(wing1);
        AttachWingToBody(wing2);
        if (wing1 != null) wing1RestRotation = wing1.localRotation;
        if (wing2 != null) wing2RestRotation = wing2.localRotation;

        avoidanceSide = Random.value < 0.5f ? -1 : 1;
        hasWaypoint = ChooseNextPatrolDestination();
    }

    private void Start()
    {
        if (!independentAnimations)
            return;

        legsAnimator.SetBool("walking", false);
        legsAnimator.SetBool("run", false);
        legsAnimator.Play("Base Layer.idle", 0, 0f);
        flyingAnimator.SetBool("walking", true);
        flyingAnimator.SetBool("run", false);
        flyingAnimator.Play("Base Layer.walking", 0, 0f);
        flyingAnimator.Update(0f);
    }

    private void LateUpdate()
    {
        float deltaTime = Time.deltaTime;
        if (deltaTime <= 0f)
            return;

        // The imported animation drives the original skeleton. Copy its pose after evaluation,
        // then fly only the body skeleton so the original legs stay grounded.
        if (!independentAnimations)
            CopyRigPose();
        Patrol(deltaTime);

        flapPhase += deltaTime * flapFrequency * Mathf.PI * 2f;
        float flap = Mathf.Sin(flapPhase) * flapAngle;
        Vector3 axis = flapAxis.sqrMagnitude > 0.0001f ? flapAxis.normalized : Vector3.forward;

        if (wing1 != null)
            wing1.localRotation = wing1RestRotation * Quaternion.AngleAxis(flap * wing1Direction, axis);
        if (wing2 != null)
            wing2.localRotation = wing2RestRotation * Quaternion.AngleAxis(flap * wing2Direction, axis);
    }

    private void Patrol(float deltaTime)
    {
        if (!hasWaypoint)
        {
            if (Time.time >= nextWaypointTime)
            {
                hasWaypoint = ChooseNextPatrolDestination();
                if (!hasWaypoint)
                    nextWaypointTime = Time.time + 0.5f;
            }
            return;
        }

        if ((GetBodyVisualPosition() - patrolDestination).sqrMagnitude <= waypointReachDistance * waypointReachDistance)
        {
            hasWaypoint = false;
            nextWaypointTime = Time.time + Random.Range(Mathf.Min(minWaypointPause, maxWaypointPause),
                Mathf.Max(minWaypointPause, maxWaypointPause));
            return;
        }

        Vector3 desiredPosition = patrolDestination;
        desiredPosition.y += GetBodyBob();
        MoveBodyAndFace(desiredPosition, deltaTime);
    }

    private void MoveBodyAndFace(Vector3 destination, float deltaTime)
    {
        Vector3 currentCentre = GetBodyVisualPosition();
        Vector3 toDestination = destination - currentCentre;
        float distance = toDestination.magnitude;
        if (distance <= 0.001f)
            return;

        Vector3 direction = toDestination / distance;
        float step = Mathf.Min(flightSpeed * deltaTime, distance);
        float probeDistance = Mathf.Min(distance, step + obstacleLookAhead);
        if (IsPathBlocked(currentCentre, direction, probeDistance))
        {
            if (!TryAvoidObstacle(currentCentre, direction, step, out direction))
            {
                hasWaypoint = false;
                nextWaypointTime = Time.time + 0.5f;
                return;
            }
        }

        Vector3 previousPosition = flightMover.position;
        flightMover.position = previousPosition + direction * step;

        Vector3 travelDirection = flightMover.position - previousPosition;
        if (travelDirection.sqrMagnitude <= 0.0001f)
            return;

        Vector3 horizontalDirection = Vector3.ProjectOnPlane(travelDirection, Vector3.up);
        if (horizontalDirection.sqrMagnitude <= 0.0001f)
            return;

        Quaternion facing = Quaternion.LookRotation(horizontalDirection.normalized, Vector3.up);
        flightMover.rotation = Quaternion.RotateTowards(flightMover.rotation, facing, turnSpeed * deltaTime);
    }

    private float GetBodyBob()
    {
        return Mathf.Sin(Time.time * bodyBobFrequency + bobPhase) * bodyBobHeight;
    }

    private bool ChooseNextPatrolDestination()
    {
        Vector3 currentCentre = GetBodyVisualPosition();
        Vector3 fallback = Vector3.zero;
        bool hasFallback = false;
        for (int attempt = 0; attempt < waypointAttempts; attempt++)
        {
            Vector2 offset = Random.insideUnitCircle * patrolRadius;
            Vector3 candidate = patrolCentre + new Vector3(offset.x,
                Random.Range(minFlightHeight, maxFlightHeight), offset.y);
            Vector3 route = candidate - currentCentre;
            float distance = route.magnitude;
            if (distance <= waypointReachDistance || !IsPositionClear(candidate))
                continue;

            if (IsPathBlocked(currentCentre, route / distance, distance))
            {
                if (!hasFallback)
                {
                    fallback = candidate;
                    hasFallback = true;
                }
                continue;
            }

            patrolDestination = candidate;
            return true;
        }

        if (hasFallback)
            patrolDestination = fallback;
        return hasFallback;
    }

    private bool TryAvoidObstacle(Vector3 origin, Vector3 desiredDirection, float step, out Vector3 clearDirection)
    {
        Vector3 horizontal = Vector3.ProjectOnPlane(desiredDirection, Vector3.up).normalized;
        if (horizontal.sqrMagnitude < 0.0001f)
            horizontal = transform.forward;

        for (int i = 0; i < AvoidanceAngles.Length; i++)
        {
            Vector3 candidate = Quaternion.AngleAxis(AvoidanceAngles[i] * avoidanceSide, Vector3.up) * horizontal;
            if (IsPathBlocked(origin, candidate, Mathf.Max(step, obstacleLookAhead)) ||
                !IsPositionClear(origin + candidate * step))
                continue;

            clearDirection = candidate;
            return true;
        }

        avoidanceSide = -avoidanceSide;
        clearDirection = Vector3.zero;
        return false;
    }

    private bool IsPositionClear(Vector3 position)
    {
        int count = Physics.OverlapSphereNonAlloc(position, clearanceRadius, overlapHits,
            obstacleLayers, QueryTriggerInteraction.Ignore);
        if (count == overlapHits.Length)
            return false;

        for (int i = 0; i < count; i++)
            if (overlapHits[i] != null && !overlapHits[i].transform.IsChildOf(transform))
                return false;

        return true;
    }

    private bool IsPathBlocked(Vector3 origin, Vector3 direction, float distance)
    {
        if (distance <= 0f)
            return false;

        int count = Physics.SphereCastNonAlloc(origin, clearanceRadius, direction, castHits,
            distance, obstacleLayers, QueryTriggerInteraction.Ignore);
        if (count == castHits.Length)
            return true;

        for (int i = 0; i < count; i++)
            if (castHits[i].collider != null && !castHits[i].collider.transform.IsChildOf(transform))
                return true;

        return false;
    }

    private Vector3 GetBodyVisualPosition()
    {
        return flightMover.position + bodyVisualOffset;
    }

    private void SetupFlyingBody()
    {
        flightMover = bodyToFly;
        SkinnedMeshRenderer bodySkin = bodyToFly.GetComponent<SkinnedMeshRenderer>();
        if (bodySkin != null && bodySkin.rootBone != null)
        {
            Transform rigRoot = bodySkin.rootBone;
            while (rigRoot.parent != null && rigRoot.parent != transform && rigRoot.parent.IsChildOf(transform))
                rigRoot = rigRoot.parent;

            if (rigRoot.parent != null && rigRoot.IsChildOf(transform))
            {
                GameObject pivotObject = new GameObject("Manananggal Flying Body Rig");
                Transform pivot = pivotObject.transform;
                pivot.SetParent(rigRoot.parent, false);
                Transform rigCopy = Instantiate(rigRoot.gameObject, pivot, false).transform;
                // The Humanoid Avatar resolves bones by the imported hierarchy's names.
                // Keep this root identical to the source; only the parent pivot gets a new name.
                rigCopy.name = rigRoot.name;

                Dictionary<Transform, Transform> boneMap = new Dictionary<Transform, Transform>();
                MapRig(rigRoot, rigCopy, boneMap);
                Transform[] originalBones = bodySkin.bones;
                Transform[] copiedBones = new Transform[originalBones.Length];
                bool allBonesFound = boneMap.TryGetValue(bodySkin.rootBone, out Transform copiedRootBone);
                for (int i = 0; i < originalBones.Length; i++)
                {
                    if (originalBones[i] == null || !boneMap.TryGetValue(originalBones[i], out copiedBones[i]))
                        allBonesFound = false;
                }

                if (allBonesFound)
                {
                    foreach (Renderer duplicateRenderer in rigCopy.GetComponentsInChildren<Renderer>(true))
                        duplicateRenderer.enabled = false;
                    foreach (Animator duplicateAnimator in rigCopy.GetComponentsInChildren<Animator>(true))
                        duplicateAnimator.enabled = false;

                    bodySkin.bones = copiedBones;
                    bodySkin.rootBone = copiedRootBone;
                    bodySkin.updateWhenOffscreen = true;
                    flightMover = pivot;
                    ConfigureIndependentAnimations(pivot);
                }
                else
                {
                    sourceRigBones.Clear();
                    flyingRigBones.Clear();
                    Destroy(pivotObject);
                    Debug.LogWarning("ManananggalFlightAI could not bind the body's skin to a separate flying rig.", this);
                }
            }
        }

        Renderer bodyRenderer = bodyToFly.GetComponent<Renderer>();
        bodyVisualOffset = bodyRenderer != null
            ? bodyRenderer.bounds.center - flightMover.position
            : bodyToFly.position - flightMover.position;
    }

    private void ConfigureIndependentAnimations(Transform pivot)
    {
        legsAnimator = GetComponent<Animator>();
        if (legsAnimator == null || legsAnimator.avatar == null ||
            !legsAnimator.avatar.isValid || !legsAnimator.avatar.isHuman || animationController == null)
        {
            Debug.LogWarning("ManananggalFlightAI needs a valid Humanoid Avatar and an animation controller with idle/walking states. The flying body will copy the leg pose until they are available.", this);
            return;
        }

        legsAnimator.runtimeAnimatorController = animationController;
        legsAnimator.applyRootMotion = false;
        legsAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        flyingAnimator = pivot.gameObject.AddComponent<Animator>();
        flyingAnimator.avatar = legsAnimator.avatar;
        flyingAnimator.runtimeAnimatorController = animationController;
        flyingAnimator.applyRootMotion = false;
        flyingAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        flyingAnimator.Rebind();
        independentAnimations = true;
    }

    private void MapRig(Transform source, Transform copy, Dictionary<Transform, Transform> boneMap)
    {
        boneMap.Add(source, copy);
        sourceRigBones.Add(source);
        flyingRigBones.Add(copy);
        for (int i = 0; i < source.childCount && i < copy.childCount; i++)
            MapRig(source.GetChild(i), copy.GetChild(i), boneMap);
    }

    private void CopyRigPose()
    {
        for (int i = 0; i < sourceRigBones.Count; i++)
        {
            Transform source = sourceRigBones[i];
            Transform copy = flyingRigBones[i];
            copy.localPosition = source.localPosition;
            copy.localRotation = source.localRotation;
            copy.localScale = source.localScale;
        }
    }

    private void FindBodyTransform()
    {
        if (bodyToFly != null)
            return;

        Transform fallbackBody = null;
        Transform[] children = GetComponentsInChildren<Transform>(true);
        foreach (Transform child in children)
        {
            if (child == transform)
                continue;

            string normalizedName = NormalizeName(child.name);
            if (normalizedName == "manananggalbody" || normalizedName == "upperbody" || normalizedName == "torso")
            {
                bodyToFly = child;
                return;
            }

            if (fallbackBody == null && normalizedName == "body")
                fallbackBody = child;
        }

        bodyToFly = fallbackBody;
    }

    private void FindWingTransforms()
    {
        Transform[] children = GetComponentsInChildren<Transform>(true);
        foreach (Transform child in children)
        {
            string normalizedName = NormalizeName(child.name);
            if (wing1 == null && (normalizedName == "wing1" || normalizedName == "leftwing"))
                wing1 = child;
            else if (wing2 == null && (normalizedName == "wing2" || normalizedName == "rightwing"))
                wing2 = child;
        }
    }

    private void AttachWingToBody(Transform wing)
    {
        if (wing != null && wing != flightMover && !wing.IsChildOf(flightMover) && wing.IsChildOf(transform))
            wing.SetParent(flightMover, true);
    }

    private static string NormalizeName(string objectName)
    {
        return objectName.ToLowerInvariant()
            .Replace(" ", string.Empty)
            .Replace("_", string.Empty)
            .Replace("-", string.Empty);
    }
}
