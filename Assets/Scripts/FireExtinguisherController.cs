using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.GrabAPI;
using Oculus.Interaction.HandGrab;
using Oculus.Interaction.Input;
using Oculus.Interaction.Locomotion;
using UnityEngine;
using UnityEngine.Events;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

/// <summary>
/// Coordinates the full VR fire extinguisher sequence:
/// 1. Highlight Fire_Extinguisher_Pin in green; player picks and drops the pin to unlock the handle.
/// 2. Highlight Fire_Extinguisher_Handle in green; player presses it once (rotates downward) to arm spray.
/// 3. When player goes near fire, highlight Fire_Extinguisher_Nozzle in green; highlight turns off while holding
///    nozzle, returns if dropped while fire still burns, and turns off permanently once fire is extinguished.
/// </summary>
public class FireExtinguisherController : MonoBehaviour
{
    [Header("Extinguisher References")]
    [SerializeField] private Grabbable extinguisherGrabbable;
    [SerializeField] private Grabbable pinGrabbable;
    [SerializeField] private PointableElement handlePointable;
    [SerializeField] private Grabbable nozzleGrabbable;
    [SerializeField] private ExtinguisherNozzle nozzle;
    [SerializeField] private MeshRenderer bezierCurveRenderer;
    [SerializeField] private ExtinguishableFire targetFire;

    [Header("Hose Settings")]
    [SerializeField] private bool dynamicHoseFollowsNozzle = true;
    [SerializeField] private float hoseRadius = 0.018f;

    [Header("Conditional Interactables")]
    [SerializeField] private Behaviour[] pinGrabInteractables;
    [SerializeField] private Behaviour[] nozzleGrabInteractables;
    [SerializeField] private Behaviour[] handleCloseInteractables;

    [Header("Handle Press Animation")]
    [SerializeField] private Vector3 handlePressedEulerOffset = new Vector3(0f, -25f, 0f);
    [SerializeField] private float handlePressDuration = 0.15f;

    [Header("Proximity & Highlight")]
    [SerializeField] private float nearFireDistance = 4.5f;
    [SerializeField] private Color highlightColor = new Color(0.15f, 1f, 0.25f, 1f);
    [SerializeField] private float highlightEmissionIntensity = 2.0f;

    [Header("Sequence Control")]
    [SerializeField] private bool externalSequenceControl;

    [Header("Collider Fitting")]
    [SerializeField] private bool fitCollidersToMesh = true;
    [SerializeField] private float minPinColliderSize = 0.08f;
    [SerializeField] private float minHandleColliderSize = 0.10f;
    [SerializeField] private float minNozzleColliderSize = 0.12f;

    [Header("Behavior")]
    [SerializeField] private bool resetHandleOnExtinguisherRelease = false;
    [SerializeField] private bool returnNozzleToRestOnRelease = true;

    [Header("Events")]
    [SerializeField] private UnityEvent onExtinguisherGrabbed;
    [SerializeField] private UnityEvent onPinRemoved;
    [SerializeField] private UnityEvent onHandleActivated;
    [SerializeField] private UnityEvent onSprayStarted;
    [SerializeField] private UnityEvent onSprayStopped;
    [SerializeField] private UnityEvent onFireExtinguished;

    private bool passSequenceStarted;
    private bool extinguisherBodyHighlightRequested;
    private bool isExtinguisherGrabbed;
    private bool hasExtinguisherBeenGrabbed;
    private bool wasPinPicked;
    private bool isPinRemoved;
    private float pinRemovedTime;
    private bool isHandleActivated;
    private bool isHandlePointerHeld;
    private bool hasNotifiedHandleActivatedOnce;
    private bool ignoreHandleTriggerUntilReleased;
    private bool hasApproachedFire;
    private bool isNozzleHeld;
    private bool hasNotifiedFireExtinguished;
    private bool isEndingPlacementLocked;

    private Vector3 nozzleRestLocalPosition;
    private Quaternion nozzleRestLocalRotation;
    private bool hasNozzleRestPose;

    private Rigidbody extinguisherRigidbody;
    private Rigidbody pinRigidbody;
    private Collider pinCollider;
    private PhysicsMaterial zeroBounceMaterial;
    private Vector3 pinWorldScale = Vector3.one;
    private bool hasPinWorldScale;
    private readonly List<Behaviour> extinguisherBodyInteractables = new List<Behaviour>();
    private readonly List<IController> sceneControllers = new List<IController>();
    private bool controllersCached;

    private Quaternion handleInitialLocalRotation;
    private Quaternion handleTargetLocalRotation;
    private float handlePressBlend;

    private PartHighlight extinguisherBodyHighlight;
    private PartHighlight pinHighlight;
    private PartHighlight handleHighlight;
    private PartHighlight nozzleHighlight;

    private const int HoseLengthSegments = 18;
    private const int HoseRadialSegments = 10;
    private MeshRenderer dynamicHoseRenderer;
    private Mesh dynamicHoseMesh;
    private Vector3[] hoseVertices;
    private Vector3[] hoseNormals;
    private Vector3 tankValveLocalAnchor;
    private Vector3 tankValveLocalTangent;
    private Vector3 nozzleHoseSocketLocal;
    private Vector3 nozzleHoseTangentLocal;
    private float resolvedHoseRadius;
    private bool hasDynamicHose;

    private Vector3 initialPlacementPosition;
    private Quaternion initialPlacementRotation;
    private GameObject placementOutlineRoot;
    private Material placementOutlineMaterial;
    private bool placementOutlineActive;
    private static readonly int OutlineBaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int OutlineColorId = Shader.PropertyToID("_Color");
    private static readonly int OutlineEmissionColorId = Shader.PropertyToID("_EmissionColor");

    public bool IsExtinguisherGrabbed => isExtinguisherGrabbed;
    public bool HasExtinguisherBeenGrabbed => hasExtinguisherBeenGrabbed;
    public bool IsPassSequenceStarted => passSequenceStarted;
    public bool IsPinRemoved => isPinRemoved;
    public bool IsHandleActivated => isHandleActivated;
    public bool IsNozzleHeld => isNozzleHeld;
    public bool IsFireExtinguished => targetFire != null && targetFire.IsExtinguished;
    public Color HighlightColor => highlightColor;
    public float HighlightEmissionIntensity => highlightEmissionIntensity;

    public sealed class PartHighlight
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private readonly MeshRenderer[] renderers;
        private readonly Material[][] originalMaterials;
        private readonly Material[][] highlightMaterials;
        private readonly Color tintColor;
        private readonly float baseIntensity;
        private bool isHighlighted;

        public PartHighlight(GameObject root, Color color, float emissionIntensity)
            : this(root != null ? root.GetComponentsInChildren<MeshRenderer>(true) : System.Array.Empty<MeshRenderer>(), color, emissionIntensity)
        {
        }

        public PartHighlight(MeshRenderer[] targetRenderers, Color color, float emissionIntensity)
        {
            tintColor = color;
            baseIntensity = emissionIntensity;

            if (targetRenderers == null || targetRenderers.Length == 0)
            {
                renderers = System.Array.Empty<MeshRenderer>();
                originalMaterials = System.Array.Empty<Material[]>();
                highlightMaterials = System.Array.Empty<Material[]>();
                return;
            }

            renderers = targetRenderers;
            originalMaterials = new Material[renderers.Length][];
            highlightMaterials = new Material[renderers.Length][];

            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null)
                {
                    originalMaterials[i] = System.Array.Empty<Material>();
                    highlightMaterials[i] = System.Array.Empty<Material>();
                    continue;
                }

                Material[] shared = renderers[i].sharedMaterials;
                originalMaterials[i] = shared;
                highlightMaterials[i] = new Material[shared.Length];

                for (int j = 0; j < shared.Length; j++)
                {
                    Material inst = shared[j] != null ? new Material(shared[j]) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
                    inst.EnableKeyword("_EMISSION");
                    if (inst.HasProperty(BaseColorId))
                    {
                        inst.SetColor(BaseColorId, Color.Lerp(inst.GetColor(BaseColorId), color, 0.55f));
                    }
                    if (inst.HasProperty(ColorId))
                    {
                        inst.SetColor(ColorId, Color.Lerp(inst.GetColor(ColorId), color, 0.55f));
                    }
                    if (inst.HasProperty(EmissionColorId))
                    {
                        inst.SetColor(EmissionColorId, color * emissionIntensity);
                    }
                    highlightMaterials[i][j] = inst;
                }
            }
        }

        public void SetHighlighted(bool active)
        {
            if (isHighlighted == active)
            {
                return;
            }

            isHighlighted = active;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].sharedMaterials = active ? highlightMaterials[i] : originalMaterials[i];
                }
            }
        }

        public void UpdatePulse(float pulseMultiplier)
        {
            if (!isHighlighted)
            {
                return;
            }

            Color pulsed = tintColor * (baseIntensity * pulseMultiplier);
            for (int i = 0; i < highlightMaterials.Length; i++)
            {
                for (int j = 0; j < highlightMaterials[i].Length; j++)
                {
                    Material mat = highlightMaterials[i][j];
                    if (mat != null && mat.HasProperty(EmissionColorId))
                    {
                        mat.SetColor(EmissionColorId, pulsed);
                    }
                }
            }
        }

        public void Dispose()
        {
            SetHighlighted(false);
            for (int i = 0; i < highlightMaterials.Length; i++)
            {
                for (int j = 0; j < highlightMaterials[i].Length; j++)
                {
                    if (highlightMaterials[i][j] != null)
                    {
                        Destroy(highlightMaterials[i][j]);
                    }
                }
            }
        }
    }

    private void Awake()
    {
        initialPlacementPosition = transform.position;
        initialPlacementRotation = transform.rotation;

        ResolveReferences();

        if (fitCollidersToMesh)
        {
            if (pinGrabbable != null)
            {
                FitBoxColliderToMesh(pinGrabbable.gameObject, minPinColliderSize);
            }

            if (handlePointable != null)
            {
                FitBoxColliderToMesh(handlePointable.gameObject, minHandleColliderSize);
            }

            if (nozzleGrabbable != null)
            {
                FitBoxColliderToMesh(nozzleGrabbable.gameObject, minNozzleColliderSize);
            }
        }

        if (extinguisherGrabbable != null)
        {
            extinguisherRigidbody = extinguisherGrabbable.GetComponent<Rigidbody>();
            if (extinguisherRigidbody != null)
            {
                // Float at start until the player grabs and releases the extinguisher once.
                extinguisherRigidbody.isKinematic = true;
                extinguisherRigidbody.useGravity = false;
                extinguisherRigidbody.collisionDetectionMode = CollisionDetectionMode.Continuous;
            }
        }

        zeroBounceMaterial = CreateZeroBounceMaterial("ExtinguisherNoBounceMat");
        EnsureExtinguisherSolidCollider();
        ConfigureExtinguisherHandGrabInteractables();
        CollectExtinguisherBodyInteractables();

        if (pinGrabbable != null)
        {
            pinRigidbody = pinGrabbable.GetComponent<Rigidbody>();
            pinCollider = pinGrabbable.GetComponent<Collider>();
            if (pinGrabbable.Transform != null)
            {
                pinWorldScale = pinGrabbable.Transform.lossyScale;
                hasPinWorldScale = true;
            }

            if (pinRigidbody != null)
            {
                pinRigidbody.isKinematic = true;
                pinRigidbody.useGravity = false;
                pinRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            }

            if (pinCollider != null)
            {
                pinCollider.isTrigger = true;
            }
        }

        if (handlePointable != null)
        {
            handleInitialLocalRotation = handlePointable.transform.localRotation;
            handleTargetLocalRotation = handleInitialLocalRotation * Quaternion.Euler(handlePressedEulerOffset);
        }

        if (nozzleGrabbable != null && nozzleGrabbable.Transform != null)
        {
            nozzleRestLocalPosition = nozzleGrabbable.Transform.localPosition;
            nozzleRestLocalRotation = nozzleGrabbable.Transform.localRotation;
            hasNozzleRestPose = true;
        }

        if (dynamicHoseFollowsNozzle)
        {
            InitializeDynamicHose();
        }

        Transform pinRoot = pinGrabbable != null ? pinGrabbable.transform : null;
        Transform handleRoot = handlePointable != null ? handlePointable.transform : null;
        Transform nozzleRoot = nozzleGrabbable != null ? nozzleGrabbable.transform : null;

        extinguisherBodyHighlight = new PartHighlight(
            CollectExclusivePartRenderers(transform, pinRoot, handleRoot, nozzleRoot),
            highlightColor,
            highlightEmissionIntensity);
        pinHighlight = new PartHighlight(
            CollectExclusivePartRenderers(pinRoot, handleRoot, nozzleRoot),
            highlightColor,
            highlightEmissionIntensity);
        handleHighlight = new PartHighlight(
            CollectExclusivePartRenderers(handleRoot, pinRoot, nozzleRoot),
            highlightColor,
            highlightEmissionIntensity);
        nozzleHighlight = new PartHighlight(
            CollectExclusivePartRenderers(nozzleRoot, pinRoot, handleRoot),
            highlightColor,
            highlightEmissionIntensity);

        passSequenceStarted = !externalSequenceControl;
        // If no pin is wired, allow next PASS step immediately once PASS starts
        isPinRemoved = pinGrabbable == null;
        pinRemovedTime = isPinRemoved ? Time.time : 0f;

        SetBehavioursEnabled(pinGrabInteractables, passSequenceStarted && !isPinRemoved);
        SetBehavioursEnabled(handleCloseInteractables, false);
        SetBehavioursEnabled(nozzleGrabInteractables, passSequenceStarted && isExtinguisherGrabbed && isPinRemoved);

        if (nozzle != null)
        {
            nozzle.SetSpraying(false);
        }

        SetPlacementOutlineActive(false);
        UpdateHighlights();
    }

    private void Start()
    {
        IgnorePlayerRigCollisions();
        IgnorePinExtinguisherCollisions();
    }

    private void OnEnable()
    {
        if (extinguisherGrabbable != null)
        {
            extinguisherGrabbable.WhenPointerEventRaised += OnExtinguisherPointerEvent;
        }

        if (pinGrabbable != null)
        {
            pinGrabbable.WhenPointerEventRaised += OnPinPointerEvent;
        }

        if (handlePointable != null)
        {
            handlePointable.WhenPointerEventRaised += OnHandlePointerEvent;
        }

        if (nozzleGrabbable != null)
        {
            nozzleGrabbable.WhenPointerEventRaised += OnNozzlePointerEvent;
        }
    }

    private void OnDisable()
    {
        if (extinguisherGrabbable != null)
        {
            extinguisherGrabbable.WhenPointerEventRaised -= OnExtinguisherPointerEvent;
        }

        if (pinGrabbable != null)
        {
            pinGrabbable.WhenPointerEventRaised -= OnPinPointerEvent;
        }

        if (handlePointable != null)
        {
            handlePointable.WhenPointerEventRaised -= OnHandlePointerEvent;
        }

        if (nozzleGrabbable != null)
        {
            nozzleGrabbable.WhenPointerEventRaised -= OnNozzlePointerEvent;
        }

        isExtinguisherGrabbed = false;
        isNozzleHeld = false;
        UpdateSprayingState();
    }

    private void OnDestroy()
    {
        extinguisherBodyHighlight?.Dispose();
        pinHighlight?.Dispose();
        handleHighlight?.Dispose();
        nozzleHighlight?.Dispose();

        if (dynamicHoseMesh != null)
        {
            Destroy(dynamicHoseMesh);
        }

        if (placementOutlineRoot != null)
        {
            Destroy(placementOutlineRoot);
        }

        if (placementOutlineMaterial != null)
        {
            Destroy(placementOutlineMaterial);
        }

        if (zeroBounceMaterial != null)
        {
            Destroy(zeroBounceMaterial);
        }
    }

    private void FixedUpdate()
    {
        if (!isExtinguisherGrabbed &&
            hasExtinguisherBeenGrabbed &&
            extinguisherRigidbody != null &&
            !extinguisherRigidbody.isKinematic)
        {
            Vector3 vel = extinguisherRigidbody.linearVelocity;
            if (vel.y > 0.12f)
            {
                vel.y = 0f;
                extinguisherRigidbody.linearVelocity = vel;
            }
        }
    }

    private void Update()
    {
        UpdateExtinguisherBodyInteractablesLock();
        UpdateHandlePressAnimation();
        CheckHandleSqueezeTriggerInput();
        UpdateFireApproachAndHighlights();
        UpdatePlacementOutlinePulse();
        CheckFireExtinguishedCompletion();
    }

    private void LateUpdate()
    {
        EnforcePinScaleIfDetached();
        UpdateDynamicHose();
    }

    /// <summary>
    /// Enables or disables the green highlight on the extinguisher tank body (Step 4).
    /// </summary>
    public void SetExtinguisherBodyHighlighted(bool highlighted)
    {
        extinguisherBodyHighlightRequested = highlighted;
        UpdateHighlights();
    }

    /// <summary>
    /// Shows or hides the glowing placement outline at the extinguisher's original position.
    /// </summary>
    public void SetPlacementOutlineActive(bool active)
    {
        placementOutlineActive = false;
        if (placementOutlineRoot != null && placementOutlineRoot.activeSelf)
        {
            placementOutlineRoot.SetActive(false);
        }
    }

    /// <summary>
    /// Snaps the extinguisher cleanly to its original spot and locks all grabs when placed inside the ending outline.
    /// </summary>
    public bool TryCompleteEndingPlacement(float snapDistance = 0.65f)
    {
        if (isEndingPlacementLocked)
        {
            return true;
        }

        if (!placementOutlineActive)
        {
            return false;
        }

        float dist = Vector3.Distance(transform.position, initialPlacementPosition);
        bool readyToSnap = (!isExtinguisherGrabbed && dist <= snapDistance) || dist <= 0.30f;
        if (!readyToSnap)
        {
            return false;
        }

        SnapAndLockAtEndingPose();
        return true;
    }

    /// <summary>
    /// Immediately snaps the extinguisher to its starting stand and permanently disables grabbing it.
    /// </summary>
    public void SnapAndLockAtEndingPose()
    {
        if (isEndingPlacementLocked)
        {
            return;
        }

        isEndingPlacementLocked = true;
        isExtinguisherGrabbed = false;
        isNozzleHeld = false;
        isHandlePointerHeld = false;
        isHandleActivated = false;
        handlePressBlend = 0f;
        if (handlePointable != null)
        {
            handlePointable.transform.localRotation = handleInitialLocalRotation;
        }

        if (nozzle != null)
        {
            nozzle.SetSpraying(false);
        }

        RestoreNozzleRestPose();
        SetPlacementOutlineActive(false);

        SetBehavioursEnabled(pinGrabInteractables, false);
        SetBehavioursEnabled(handleCloseInteractables, false);
        SetBehavioursEnabled(nozzleGrabInteractables, false);

        if (extinguisherGrabbable != null)
        {
            extinguisherGrabbable.enabled = false;
        }

        Behaviour[] allBehaviours = GetComponentsInChildren<Behaviour>(true);
        for (int i = 0; i < allBehaviours.Length; i++)
        {
            if (allBehaviours[i] is IInteractableView)
            {
                allBehaviours[i].enabled = false;
            }
        }

        if (extinguisherRigidbody != null)
        {
            extinguisherRigidbody.linearVelocity = Vector3.zero;
            extinguisherRigidbody.angularVelocity = Vector3.zero;
            extinguisherRigidbody.isKinematic = true;
            extinguisherRigidbody.useGravity = false;
        }

        transform.SetPositionAndRotation(initialPlacementPosition, initialPlacementRotation);
        UpdateHighlights();
        UpdateSprayingState();
        UpdateDynamicHose();
    }

    /// <summary>
    /// Unlocks and begins the guided PASS sequence (5.1 Pin -> 5.2 Handle -> 5.3 Nozzle & Spray).
    /// </summary>
    public void StartPassSequence()
    {
        passSequenceStarted = true;
        extinguisherBodyHighlightRequested = false;

        SetBehavioursEnabled(pinGrabInteractables, !isPinRemoved);
        SetBehavioursEnabled(handleCloseInteractables, false);
        SetBehavioursEnabled(nozzleGrabInteractables, isExtinguisherGrabbed && isPinRemoved);

        UpdateHighlights();
        UpdateSprayingState();
    }

    /// <summary>
    /// Press/squeezes the extinguisher handle (e.g. external trigger or fallback button).
    /// </summary>
    public void ActivateHandle()
    {
        if (!passSequenceStarted || !isPinRemoved)
        {
            return;
        }

        if (Time.time - pinRemovedTime < 0.2f)
        {
            return;
        }

        SetHandlePressedState(true);
    }

    private void SetHandlePressedState(bool pressed)
    {
        if (isHandleActivated == pressed)
        {
            return;
        }

        isHandleActivated = pressed;
        if (isHandleActivated && !hasNotifiedHandleActivatedOnce)
        {
            hasNotifiedHandleActivatedOnce = true;
            onHandleActivated?.Invoke();
        }

        UpdateHighlights();
        UpdateSprayingState();
    }

    private void CheckHandleSqueezeTriggerInput()
    {
        bool fireStillBurning = targetFire == null || !targetFire.IsExtinguished;
        bool canControlHandle = passSequenceStarted &&
            isExtinguisherGrabbed &&
            isPinRemoved &&
            Time.time - pinRemovedTime >= 0.2f &&
            (!externalSequenceControl || fireStillBurning);

        if (!canControlHandle)
        {
            SetHandlePressedState(false);
            return;
        }

        bool handleButtonHeld = IsHandleControllerButtonHeld() || isHandlePointerHeld || Input.GetKey(KeyCode.Space);
        SetHandlePressedState(handleButtonHeld);
    }

    private bool IsHandleControllerButtonHeld()
    {
        if (!TryGetExtinguisherGrabHandedness(out Handedness handleHand))
        {
            return false;
        }

        bool triggerDown = IsControllerButtonHeld(handleHand, ControllerButtonUsage.TriggerButton);
        if (ignoreHandleTriggerUntilReleased)
        {
            if (!triggerDown)
            {
                ignoreHandleTriggerUntilReleased = false;
            }
            else
            {
                triggerDown = false;
            }
        }

        if (triggerDown)
        {
            return true;
        }

        return IsControllerButtonHeld(
            handleHand,
            ControllerButtonUsage.PrimaryButton | ControllerButtonUsage.SecondaryButton);
    }

    private bool TryGetExtinguisherGrabHandedness(out Handedness handedness)
    {
        for (int i = 0; i < extinguisherBodyInteractables.Count; i++)
        {
            if (extinguisherBodyInteractables[i] is not IInteractableView view)
            {
                continue;
            }

            foreach (IInteractorView interactor in view.SelectingInteractorViews)
            {
                if (TryResolveInteractorHandedness(interactor, out handedness))
                {
                    return true;
                }
            }
        }

        handedness = Handedness.Left;
        return false;
    }

    private static bool TryResolveInteractorHandedness(IInteractorView interactor, out Handedness handedness)
    {
        if (interactor is IHandGrabInteractor handGrabInteractor && handGrabInteractor.Hand != null)
        {
            try
            {
                handedness = handGrabInteractor.Hand.Handedness;
                return true;
            }
            catch (System.Exception)
            {
            }
        }

        if (interactor is Component comp)
        {
            IController ctrl = comp.GetComponentInParent<IController>();
            if (TryGetControllerHandednessSafe(ctrl, out handedness))
            {
                return true;
            }

            IHand hand = comp.GetComponentInParent<IHand>();
            if (hand != null)
            {
                try
                {
                    handedness = hand.Handedness;
                    return true;
                }
                catch (System.Exception)
                {
                }
            }

            Transform current = comp.transform;
            while (current != null)
            {
                string n = current.name;
                if (n.IndexOf("Left", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    handedness = Handedness.Left;
                    return true;
                }
                if (n.IndexOf("Right", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    handedness = Handedness.Right;
                    return true;
                }
                current = current.parent;
            }
        }

        handedness = Handedness.Left;
        return false;
    }

    private static bool TryGetControllerHandednessSafe(IController ctrl, out Handedness handedness)
    {
        if (ctrl != null && (!(ctrl is Component c) || c.gameObject.activeInHierarchy))
        {
            try
            {
                if (ctrl.IsConnected)
                {
                    handedness = ctrl.Handedness;
                    return true;
                }
            }
            catch (System.Exception)
            {
            }
        }

        handedness = Handedness.Left;
        return false;
    }

    private void CacheSceneControllersIfNeeded()
    {
        if (controllersCached)
        {
            return;
        }

        controllersCached = true;
        sceneControllers.Clear();
        MonoBehaviour[] behaviours = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < behaviours.Length; i++)
        {
            if (behaviours[i] is IController controller)
            {
                sceneControllers.Add(controller);
            }
        }
    }

    private bool IsControllerButtonHeld(Handedness handedness, ControllerButtonUsage buttons)
    {
        OVRInput.Controller ovrCtrl = handedness == Handedness.Left
            ? OVRInput.Controller.LTouch
            : OVRInput.Controller.RTouch;

        if ((buttons & ControllerButtonUsage.TriggerButton) != 0 &&
            (OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, ovrCtrl) ||
             OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger, ovrCtrl) > 0.25f))
        {
            return true;
        }

        if ((buttons & ControllerButtonUsage.PrimaryButton) != 0 &&
            OVRInput.Get(OVRInput.Button.One, ovrCtrl))
        {
            return true;
        }

        if ((buttons & ControllerButtonUsage.SecondaryButton) != 0 &&
            OVRInput.Get(OVRInput.Button.Two, ovrCtrl))
        {
            return true;
        }

        CacheSceneControllersIfNeeded();
        for (int i = 0; i < sceneControllers.Count; i++)
        {
            IController ctrl = sceneControllers[i];
            if (TryGetControllerHandednessSafe(ctrl, out Handedness ctrlHand) &&
                ctrlHand == handedness &&
                ctrl.IsButtonUsageAnyActive(buttons))
            {
                return true;
            }
        }

        return false;
    }

    private void CheckFireExtinguishedCompletion()
    {
        if (hasNotifiedFireExtinguished || targetFire == null || !targetFire.IsExtinguished)
        {
            return;
        }

        hasNotifiedFireExtinguished = true;
        UpdateHighlights();
        UpdateSprayingState();
        onFireExtinguished?.Invoke();
    }

    private void OnExtinguisherPointerEvent(PointerEvent evt)
    {
        if (isEndingPlacementLocked)
        {
            return;
        }

        if (evt.Type != PointerEventType.Select &&
            evt.Type != PointerEventType.Unselect &&
            evt.Type != PointerEventType.Cancel)
        {
            return;
        }

        bool grabbed = extinguisherGrabbable != null && extinguisherGrabbable.SelectingPointsCount > 0;
        if (grabbed == isExtinguisherGrabbed)
        {
            return;
        }

        isExtinguisherGrabbed = grabbed;

        if (grabbed)
        {
            hasExtinguisherBeenGrabbed = true;
            extinguisherBodyHighlightRequested = false;
            ignoreHandleTriggerUntilReleased = TryGetExtinguisherGrabHandedness(out Handedness grabHand)
                && IsControllerButtonHeld(grabHand, ControllerButtonUsage.TriggerButton);
            onExtinguisherGrabbed?.Invoke();
        }

        bool canUsePassParts = passSequenceStarted && isExtinguisherGrabbed;
        SetBehavioursEnabled(handleCloseInteractables, false);
        SetBehavioursEnabled(nozzleGrabInteractables, canUsePassParts && isPinRemoved);

        if (!isExtinguisherGrabbed)
        {
            isNozzleHeld = false;
            isHandlePointerHeld = false;
            isHandleActivated = false;
            ignoreHandleTriggerUntilReleased = false;
            RestoreNozzleRestPose();

            if (hasExtinguisherBeenGrabbed)
            {
                SetRigidbodyDynamic(extinguisherRigidbody, CollisionDetectionMode.ContinuousDynamic);
                if (extinguisherRigidbody != null)
                {
                    extinguisherRigidbody.linearDamping = 1.2f;
                    extinguisherRigidbody.angularDamping = 3.0f;
                    Vector3 v = extinguisherRigidbody.linearVelocity;
                    if (v.y > 0f)
                    {
                        v.y = 0f;
                    }
                    if (v.sqrMagnitude > 4f)
                    {
                        v = v.normalized * 2f;
                    }
                    extinguisherRigidbody.linearVelocity = v;
                    extinguisherRigidbody.angularVelocity = Vector3.ClampMagnitude(extinguisherRigidbody.angularVelocity, 3f);
                }
            }

            if (resetHandleOnExtinguisherRelease)
            {
                isHandleActivated = false;
            }
        }

        UpdateExtinguisherBodyInteractablesLock();
        UpdateHighlights();
        UpdateSprayingState();
    }

    private void OnPinPointerEvent(PointerEvent evt)
    {
        if (!passSequenceStarted || isPinRemoved || pinGrabbable == null)
        {
            return;
        }

        if (evt.Type == PointerEventType.Select)
        {
            wasPinPicked = true;
            DetachPinPreservingScale();
            UpdateHighlights();
            return;
        }

        if ((evt.Type == PointerEventType.Unselect || evt.Type == PointerEventType.Cancel) &&
            wasPinPicked &&
            pinGrabbable.SelectingPointsCount == 0)
        {
            isPinRemoved = true;
            pinRemovedTime = Time.time;
            DetachPinPreservingScale();
            SetBehavioursEnabled(pinGrabInteractables, false);

            if (pinCollider != null)
            {
                if (fitCollidersToMesh && pinGrabbable != null)
                {
                    FitBoxColliderToMesh(pinGrabbable.gameObject, 0.015f);
                }
                pinCollider.isTrigger = false;
                pinCollider.sharedMaterial = zeroBounceMaterial;
            }

            IgnorePinExtinguisherCollisions();
            SetRigidbodyDynamic(pinRigidbody, CollisionDetectionMode.ContinuousDynamic);

            if (isExtinguisherGrabbed)
            {
                SetBehavioursEnabled(nozzleGrabInteractables, true);
            }

            onPinRemoved?.Invoke();
            UpdateHighlights();
        }
    }

    private void OnHandlePointerEvent(PointerEvent evt)
    {
        if (evt.Type == PointerEventType.Select)
        {
            isHandlePointerHeld = true;
        }
        else if (evt.Type == PointerEventType.Unselect || evt.Type == PointerEventType.Cancel)
        {
            isHandlePointerHeld = false;
        }
    }

    private void OnNozzlePointerEvent(PointerEvent evt)
    {
        if (evt.Type != PointerEventType.Select &&
            evt.Type != PointerEventType.Unselect &&
            evt.Type != PointerEventType.Cancel)
        {
            return;
        }

        isNozzleHeld = nozzleGrabbable != null && nozzleGrabbable.SelectingPointsCount > 0;

        if (!isNozzleHeld)
        {
            RestoreNozzleRestPose();
        }

        UpdateHighlights();
        UpdateSprayingState();
    }

    private void UpdateHandlePressAnimation()
    {
        if (handlePointable == null)
        {
            return;
        }

        float targetBlend = isHandleActivated ? 1f : 0f;
        if (Mathf.Approximately(handlePressBlend, targetBlend))
        {
            return;
        }

        if (handlePressDuration <= 0.001f)
        {
            handlePressBlend = targetBlend;
        }
        else
        {
            handlePressBlend = Mathf.MoveTowards(handlePressBlend, targetBlend, Time.deltaTime / handlePressDuration);
        }

        handlePointable.transform.localRotation = Quaternion.Slerp(handleInitialLocalRotation, handleTargetLocalRotation, handlePressBlend);
    }

    private void DetachPinPreservingScale()
    {
        if (pinGrabbable == null || pinGrabbable.Transform == null)
        {
            return;
        }

        Transform pinTransform = pinGrabbable.Transform;
        if (pinTransform.parent != null)
        {
            pinTransform.SetParent(null, true);
        }

        if (hasPinWorldScale)
        {
            pinTransform.localScale = pinWorldScale;
        }

        // Re-initialize GrabFreeTransformer after unparenting so its cached relative scale matches world scale.
        if (pinGrabbable.TryGetComponent(out GrabFreeTransformer grabFree))
        {
            grabFree.Initialize(pinGrabbable);
        }
    }

    private void EnforcePinScaleIfDetached()
    {
        if (!wasPinPicked || !hasPinWorldScale || pinGrabbable == null || pinGrabbable.Transform == null)
        {
            return;
        }

        if (pinGrabbable.Transform.parent == null && pinGrabbable.Transform.localScale != pinWorldScale)
        {
            pinGrabbable.Transform.localScale = pinWorldScale;
        }
    }

    private static void SetRigidbodyDynamic(Rigidbody rb, CollisionDetectionMode detectionMode)
    {
        if (rb == null)
        {
            return;
        }

        rb.isKinematic = false;
        rb.useGravity = true;
        rb.collisionDetectionMode = detectionMode;
        rb.WakeUp();
    }

    private void EnsureExtinguisherSolidCollider()
    {
        if (extinguisherRigidbody == null)
        {
            return;
        }

        BoxCollider[] colliders = GetComponentsInChildren<BoxCollider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            BoxCollider col = colliders[i];
            if (col == null)
            {
                continue;
            }

            // Only modify colliders owned directly by the extinguisher root Rigidbody, not child pin/handle/nozzle Rigidbodies.
            Rigidbody ownerRb = col.GetComponentInParent<Rigidbody>();
            if (ownerRb == extinguisherRigidbody && col.gameObject.name.Contains("geo_020"))
            {
                col.isTrigger = false;
                if (zeroBounceMaterial != null)
                {
                    col.sharedMaterial = zeroBounceMaterial;
                }
            }
        }
    }

    public static PhysicsMaterial CreateZeroBounceMaterial(string matName)
    {
        return new PhysicsMaterial(matName)
        {
            bounciness = 0f,
            bounceCombine = PhysicsMaterialCombine.Minimum,
            dynamicFriction = 0.85f,
            staticFriction = 0.9f,
            frictionCombine = PhysicsMaterialCombine.Maximum
        };
    }

    private void IgnorePinExtinguisherCollisions()
    {
        if (pinCollider == null)
        {
            return;
        }

        Collider[] extinguisherColliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < extinguisherColliders.Length; i++)
        {
            Collider col = extinguisherColliders[i];
            if (col != null && col != pinCollider)
            {
                Physics.IgnoreCollision(pinCollider, col, true);
            }
        }
    }

    private void ConfigureExtinguisherHandGrabInteractables()
    {
        if (extinguisherRigidbody == null)
        {
            return;
        }

        HandGrabInteractable[] existing = GetComponentsInChildren<HandGrabInteractable>(true);
        bool hasLeftPose = false;
        bool hasRightPose = false;
        HandGrabInteractable leftPoseSource = null;
        HandGrabInteractable rightPoseSource = null;

        for (int i = 0; i < existing.Length; i++)
        {
            HandGrabInteractable hgi = existing[i];
            if (hgi == null || hgi.Rigidbody != extinguisherRigidbody)
            {
                continue;
            }

            // Ensure Grip alone (without requiring Index finger curl) can grab the extinguisher handle cleanly.
            hgi.InjectPalmGrabRules(GrabbingRule.DefaultPalmRule);

            if (hgi.HandGrabPoses != null && hgi.HandGrabPoses.Count > 0 && hgi.HandGrabPoses[0] != null && hgi.HandGrabPoses[0].HandPose != null)
            {
                Handedness poseHand = hgi.HandGrabPoses[0].HandPose.Handedness;
                if (poseHand == Handedness.Left)
                {
                    hasLeftPose = true;
                    if (leftPoseSource == null) leftPoseSource = hgi;
                }
                else if (poseHand == Handedness.Right)
                {
                    hasRightPose = true;
                    if (rightPoseSource == null) rightPoseSource = hgi;
                }
            }
        }

        if (hasLeftPose && !hasRightPose && leftPoseSource != null)
        {
            CreateMirroredHandGrabInteractable(leftPoseSource, "_MirroredRight");
        }
        else if (hasRightPose && !hasLeftPose && rightPoseSource != null)
        {
            CreateMirroredHandGrabInteractable(rightPoseSource, "_MirroredLeft");
        }
    }

    private void CreateMirroredHandGrabInteractable(HandGrabInteractable source, string suffix)
    {
        HandGrabInteractable mirrored = HandGrabUtils.CreateHandGrabInteractable(transform, source.gameObject.name + suffix);
        HandGrabUtils.HandGrabInteractableData data = HandGrabUtils.SaveData(source);
        data.poses = null;
        data.palmGrabRules = GrabbingRule.DefaultPalmRule;
        HandGrabUtils.LoadData(mirrored, data);

        Transform relativeTo = source.RelativeTo != null ? source.RelativeTo : transform;
        for (int i = 0; i < source.HandGrabPoses.Count; i++)
        {
            HandGrabPose srcPose = source.HandGrabPoses[i];
            if (srcPose == null || srcPose.HandPose == null)
            {
                continue;
            }

            HandGrabPose mirrorPose = HandGrabUtils.CreateHandGrabPose(mirrored.transform, relativeTo);
            HandGrabUtils.MirrorHandGrabPose(srcPose, mirrorPose, relativeTo);
            mirrorPose.transform.SetParent(mirrored.transform, true);
            mirrored.HandGrabPoses.Add(mirrorPose);
        }
    }

    private void CollectExtinguisherBodyInteractables()
    {
        extinguisherBodyInteractables.Clear();
        if (extinguisherRigidbody == null)
        {
            return;
        }

        Behaviour[] allBehaviours = GetComponentsInChildren<Behaviour>(true);
        for (int i = 0; i < allBehaviours.Length; i++)
        {
            Behaviour behaviour = allBehaviours[i];
            if (behaviour is IInteractableView &&
                behaviour is IRigidbodyRef rbRef &&
                rbRef.Rigidbody == extinguisherRigidbody)
            {
                extinguisherBodyInteractables.Add(behaviour);
            }
        }
    }

    private void UpdateExtinguisherBodyInteractablesLock()
    {
        if (extinguisherBodyInteractables.Count == 0)
        {
            return;
        }

        if (isEndingPlacementLocked)
        {
            for (int i = 0; i < extinguisherBodyInteractables.Count; i++)
            {
                Behaviour behaviour = extinguisherBodyInteractables[i];
                if (behaviour != null && behaviour.enabled)
                {
                    behaviour.enabled = false;
                }
            }
            return;
        }

        // Keep only the active selecting interactable enabled while held so the other hand can cleanly use Pin/Handle/Nozzle.
        if (isExtinguisherGrabbed)
        {
            bool anySelected = false;
            for (int i = 0; i < extinguisherBodyInteractables.Count; i++)
            {
                if (extinguisherBodyInteractables[i] is IInteractableView view && HasSelectingInteractors(view))
                {
                    anySelected = true;
                    break;
                }
            }

            if (!anySelected)
            {
                return;
            }

            for (int i = 0; i < extinguisherBodyInteractables.Count; i++)
            {
                Behaviour behaviour = extinguisherBodyInteractables[i];
                if (behaviour == null)
                {
                    continue;
                }

                bool isSelecting = behaviour is IInteractableView view && HasSelectingInteractors(view);
                if (behaviour.enabled != isSelecting)
                {
                    behaviour.enabled = isSelecting;
                }
            }
        }
        else
        {
            for (int i = 0; i < extinguisherBodyInteractables.Count; i++)
            {
                Behaviour behaviour = extinguisherBodyInteractables[i];
                if (behaviour != null && !behaviour.enabled)
                {
                    behaviour.enabled = true;
                }
            }
        }
    }

    private static bool HasSelectingInteractors(IInteractableView view)
    {
        foreach (IInteractorView _ in view.SelectingInteractorViews)
        {
            return true;
        }
        return false;
    }

    private void IgnorePlayerRigCollisions()
    {
        Collider[] extinguisherColliders = GetComponentsInChildren<Collider>(true);
        var playerRoots = new List<Transform>();

        OVRCameraRig[] rigs = FindObjectsByType<OVRCameraRig>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < rigs.Length; i++)
        {
            if (rigs[i] != null)
            {
                playerRoots.Add(rigs[i].transform);
            }
        }

        FirstPersonLocomotor[] locomotors = FindObjectsByType<FirstPersonLocomotor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < locomotors.Length; i++)
        {
            if (locomotors[i] != null)
            {
                playerRoots.Add(locomotors[i].transform);
            }
        }

        for (int r = 0; r < playerRoots.Count; r++)
        {
            Collider[] playerColliders = playerRoots[r].GetComponentsInChildren<Collider>(true);
            for (int p = 0; p < playerColliders.Length; p++)
            {
                Collider playerCol = playerColliders[p];
                if (playerCol == null || playerCol.isTrigger)
                {
                    continue;
                }

                for (int e = 0; e < extinguisherColliders.Length; e++)
                {
                    if (extinguisherColliders[e] != null)
                    {
                        Physics.IgnoreCollision(playerCol, extinguisherColliders[e], true);
                    }
                }

                if (pinCollider != null)
                {
                    Physics.IgnoreCollision(playerCol, pinCollider, true);
                }
            }
        }
    }

    private void UpdateFireApproachAndHighlights()
    {
        if (isHandleActivated && targetFire != null && !targetFire.IsExtinguished && !hasApproachedFire)
        {
            if (IsNearFire())
            {
                hasApproachedFire = true;
            }
        }

        UpdateHighlights();

        float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * 4f);
        extinguisherBodyHighlight?.UpdatePulse(pulse);
        pinHighlight?.UpdatePulse(pulse);
        handleHighlight?.UpdatePulse(pulse);
        nozzleHighlight?.UpdatePulse(pulse);
    }

    private bool IsNearFire()
    {
        if (targetFire == null)
        {
            return false;
        }

        Vector3 firePos = targetFire.transform.position;
        if (Vector3.Distance(transform.position, firePos) <= nearFireDistance)
        {
            return true;
        }

        Camera mainCam = Camera.main;
        return mainCam != null && Vector3.Distance(mainCam.transform.position, firePos) <= nearFireDistance;
    }

    private void UpdateHighlights()
    {
        bool fireStillBurning = targetFire == null || !targetFire.IsExtinguished;

        bool showExtinguisherBody = false;
        bool showPin = false;
        bool showHandle = false;
        bool showNozzle = false;

        // Strictly mutually exclusive stages: Body (Step 4) -> Pin (5.1) -> Nozzle (5.2) -> Handle Squeeze Button (5.3)
        if (!passSequenceStarted)
        {
            showExtinguisherBody = extinguisherBodyHighlightRequested && !isExtinguisherGrabbed;
        }
        else if (!isPinRemoved)
        {
            showPin = !wasPinPicked;
        }
        else if (fireStillBurning)
        {
            if (!isNozzleHeld)
            {
                showNozzle = true;
            }
            else if (!isHandleActivated)
            {
                showHandle = true;
            }
        }

        extinguisherBodyHighlight?.SetHighlighted(showExtinguisherBody);
        pinHighlight?.SetHighlighted(showPin);
        handleHighlight?.SetHighlighted(showHandle);
        nozzleHighlight?.SetHighlighted(showNozzle);
    }

    private void UpdateSprayingState()
    {
        if (nozzle == null)
        {
            return;
        }

        bool fireStillBurning = targetFire == null || !targetFire.IsExtinguished;
        bool shouldSpray = passSequenceStarted &&
            isExtinguisherGrabbed &&
            isPinRemoved &&
            isHandleActivated &&
            isNozzleHeld &&
            (!externalSequenceControl || fireStillBurning);

        if (nozzle.IsSpraying == shouldSpray)
        {
            return;
        }

        nozzle.SetSpraying(shouldSpray);

        if (shouldSpray)
        {
            onSprayStarted?.Invoke();
        }
        else
        {
            onSprayStopped?.Invoke();
        }
    }

    private MeshRenderer[] CollectExclusivePartRenderers(Transform root, params Transform[] excludedRoots)
    {
        if (root == null)
        {
            return System.Array.Empty<MeshRenderer>();
        }

        MeshRenderer[] all = root.GetComponentsInChildren<MeshRenderer>(true);
        var filtered = new List<MeshRenderer>(all.Length);

        for (int i = 0; i < all.Length; i++)
        {
            MeshRenderer mr = all[i];
            if (mr == null || mr == dynamicHoseRenderer || mr == bezierCurveRenderer)
            {
                continue;
            }

            Transform t = mr.transform;
            bool isExcluded = false;
            for (int e = 0; e < excludedRoots.Length; e++)
            {
                if (excludedRoots[e] != null && t.IsChildOf(excludedRoots[e]))
                {
                    isExcluded = true;
                    break;
                }
            }

            if (!isExcluded)
            {
                filtered.Add(mr);
            }
        }

        return filtered.ToArray();
    }

    private void RestoreNozzleRestPose()
    {
        if (!returnNozzleToRestOnRelease || !hasNozzleRestPose || nozzleGrabbable == null || nozzleGrabbable.Transform == null)
        {
            return;
        }

        nozzleGrabbable.Transform.localPosition = nozzleRestLocalPosition;
        nozzleGrabbable.Transform.localRotation = nozzleRestLocalRotation;
    }

    private void ResolveReferences()
    {
        if (extinguisherGrabbable == null)
        {
            extinguisherGrabbable = GetComponent<Grabbable>();
        }

        if (pinGrabbable == null)
        {
            Transform pinTransform = transform.Find("Fire_Extinguisher_Pin");
            if (pinTransform != null)
            {
                pinGrabbable = pinTransform.GetComponent<Grabbable>();
            }
        }

        if (nozzle == null)
        {
            nozzle = GetComponentInChildren<ExtinguisherNozzle>(true);
        }

        if (nozzleGrabbable == null && nozzle != null)
        {
            nozzleGrabbable = nozzle.GetComponent<Grabbable>();
        }

        if (handlePointable == null)
        {
            Transform handleTransform = transform.Find("Fire_Extinguisher_Handle");
            if (handleTransform != null)
            {
                handlePointable = handleTransform.GetComponent<PointableElement>();
            }
        }

        if (bezierCurveRenderer == null)
        {
            MeshRenderer[] renderers = GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i].gameObject.name.Contains("BezierCurve"))
                {
                    bezierCurveRenderer = renderers[i];
                    break;
                }
            }
        }

        if (targetFire == null)
        {
            targetFire = FindFirstObjectByType<ExtinguishableFire>();
        }
    }

    private void InitializeDynamicHose()
    {
        if (bezierCurveRenderer == null || nozzleGrabbable == null || nozzleGrabbable.Transform == null)
        {
            return;
        }

        Transform bezierTransform = bezierCurveRenderer.transform;
        Transform nozzleTransform = nozzleGrabbable.Transform;
        Bounds b = bezierCurveRenderer.localBounds;

        // Pick whichever top endpoint of BezierCurve sits closest to the valve fitting / tank body
        // (avoids FBX X-axis negation ambiguity) and tuck slightly inside the valve collar so there is no gap.
        float valveInset = b.extents.y * 0.58f;
        Vector3 candMin = new Vector3(b.min.x, b.center.y, b.max.z - valveInset);
        Vector3 candMax = new Vector3(b.max.x, b.center.y, b.max.z - valveInset);

        Transform valveRef = transform.Find("Fire_Extinguisher_geo_022") ?? transform.Find("Fire_Extinguisher_geo_020");
        Vector3 chosenBezierValve;
        if (valveRef != null)
        {
            Vector3 refWorld = valveRef.TryGetComponent(out Renderer refRenderer) ? refRenderer.bounds.center : valveRef.position;
            float distMinSq = (bezierTransform.TransformPoint(candMin) - refWorld).sqrMagnitude;
            float distMaxSq = (bezierTransform.TransformPoint(candMax) - refWorld).sqrMagnitude;
            chosenBezierValve = distMinSq <= distMaxSq ? candMin : candMax;
        }
        else
        {
            chosenBezierValve = candMin;
        }

        float inwardSign = Mathf.Sign(b.center.x - chosenBezierValve.x);
        if (Mathf.Approximately(inwardSign, 0f))
        {
            inwardSign = 1f;
        }

        Vector3 valveEndBezierLocal = chosenBezierValve - new Vector3(inwardSign * 0.015f, 0f, 0f);
        Vector3 valveEndWorld = bezierTransform.TransformPoint(valveEndBezierLocal);
        tankValveLocalAnchor = transform.InverseTransformPoint(valveEndWorld);
        tankValveLocalTangent = transform.InverseTransformDirection(bezierTransform.TransformDirection(Vector3.right * inwardSign)).normalized;

        // Anchor p3 directly at the nozzle socket end of the BezierCurve mesh in Nozzle local space.
        Vector3 nozzlePosInBezier = bezierTransform.InverseTransformPoint(nozzleTransform.position);
        Vector3 nozzleEndBezierLocal = new Vector3(
            Mathf.Clamp(nozzlePosInBezier.x, b.min.x, b.max.x),
            b.center.y,
            b.min.z);
        Vector3 nozzleEndWorld = bezierTransform.TransformPoint(nozzleEndBezierLocal);
        nozzleHoseSocketLocal = nozzleTransform.InverseTransformPoint(nozzleEndWorld);
        nozzleHoseTangentLocal = nozzleTransform.InverseTransformDirection(bezierTransform.TransformDirection(Vector3.forward)).normalized;

        float measuredLocalRadius = transform.InverseTransformVector(bezierTransform.TransformVector(Vector3.up * b.extents.y)).magnitude;
        resolvedHoseRadius = measuredLocalRadius > 1e-4f ? measuredLocalRadius : hoseRadius;

        GameObject hoseObj = new GameObject("DynamicHoseMesh");
        hoseObj.transform.SetParent(transform, false);

        MeshFilter mf = hoseObj.AddComponent<MeshFilter>();
        dynamicHoseRenderer = hoseObj.AddComponent<MeshRenderer>();
        dynamicHoseRenderer.sharedMaterials = bezierCurveRenderer.sharedMaterials;
        dynamicHoseRenderer.enabled = false;

        int ringCount = HoseLengthSegments + 1;
        int ringVertCount = HoseRadialSegments + 1;
        hoseVertices = new Vector3[ringCount * ringVertCount];
        hoseNormals = new Vector3[ringCount * ringVertCount];

        int[] triangles = new int[HoseLengthSegments * HoseRadialSegments * 6];
        int triIdx = 0;
        for (int i = 0; i < HoseLengthSegments; i++)
        {
            int rowA = i * ringVertCount;
            int rowB = (i + 1) * ringVertCount;
            for (int j = 0; j < HoseRadialSegments; j++)
            {
                int a = rowA + j;
                int bIdx = rowA + j + 1;
                int c = rowB + j;
                int d = rowB + j + 1;

                // Clockwise outer winding so normals face outward along radialDir.
                triangles[triIdx++] = a;
                triangles[triIdx++] = bIdx;
                triangles[triIdx++] = c;

                triangles[triIdx++] = bIdx;
                triangles[triIdx++] = d;
                triangles[triIdx++] = c;
            }
        }

        dynamicHoseMesh = new Mesh { name = "DynamicExtinguisherHose" };
        dynamicHoseMesh.MarkDynamic();
        dynamicHoseMesh.vertices = hoseVertices;
        dynamicHoseMesh.normals = hoseNormals;
        dynamicHoseMesh.triangles = triangles;
        mf.sharedMesh = dynamicHoseMesh;

        hasDynamicHose = true;
    }

    private void UpdateDynamicHose()
    {
        if (!hasDynamicHose || bezierCurveRenderer == null || dynamicHoseRenderer == null || nozzleGrabbable == null)
        {
            return;
        }

        Transform nozzleTransform = nozzleGrabbable.Transform;
        bool nozzleMoved = isNozzleHeld ||
            (hasNozzleRestPose && Vector3.SqrMagnitude(nozzleTransform.localPosition - nozzleRestLocalPosition) > 1e-6f);

        if (!nozzleMoved)
        {
            if (dynamicHoseRenderer.enabled)
            {
                dynamicHoseRenderer.enabled = false;
                bezierCurveRenderer.enabled = true;
            }
            return;
        }

        bezierCurveRenderer.enabled = false;
        dynamicHoseRenderer.enabled = true;

        Vector3 p0 = tankValveLocalAnchor;
        Vector3 p3 = transform.InverseTransformPoint(nozzleTransform.TransformPoint(nozzleHoseSocketLocal));
        float span = Vector3.Distance(p0, p3);
        float tangentLen = Mathf.Clamp(span * 0.45f, 0.08f, 0.75f);

        Vector3 p1 = p0 + tankValveLocalTangent * tangentLen;
        Vector3 nozzleBackLocal = transform.InverseTransformDirection(nozzleTransform.TransformDirection(nozzleHoseTangentLocal)).normalized;
        Vector3 p2 = p3 + nozzleBackLocal * tangentLen;

        int ringCount = HoseLengthSegments + 1;
        int ringVertCount = HoseRadialSegments + 1;

        Vector3 prevTangent = (p1 - p0).sqrMagnitude > 1e-6f ? (p1 - p0).normalized : (p3 - p0).normalized;
        Vector3 refUp = Mathf.Abs(Vector3.Dot(prevTangent, Vector3.up)) > 0.9f ? Vector3.right : Vector3.up;
        Vector3 normal = Vector3.Cross(prevTangent, refUp).normalized;

        for (int i = 0; i < ringCount; i++)
        {
            float t = (float)i / HoseLengthSegments;
            Vector3 center = EvaluateCubicBezier(p0, p1, p2, p3, t);
            Vector3 tangent = EvaluateCubicBezierTangent(p0, p1, p2, p3, t);
            if (tangent.sqrMagnitude > 1e-6f)
            {
                tangent.Normalize();
            }
            else
            {
                tangent = prevTangent;
            }

            // Parallel-transport frame avoids sudden twisting along the curve
            Quaternion deltaRot = Quaternion.FromToRotation(prevTangent, tangent);
            normal = (deltaRot * normal).normalized;
            Vector3 binormal = Vector3.Cross(tangent, normal).normalized;
            prevTangent = tangent;

            int rowOffset = i * ringVertCount;
            for (int j = 0; j <= HoseRadialSegments; j++)
            {
                float angle = ((float)j / HoseRadialSegments) * Mathf.PI * 2f;
                Vector3 radialDir = (Mathf.Cos(angle) * normal + Mathf.Sin(angle) * binormal).normalized;
                hoseVertices[rowOffset + j] = center + radialDir * resolvedHoseRadius;
                hoseNormals[rowOffset + j] = radialDir;
            }
        }

        dynamicHoseMesh.vertices = hoseVertices;
        dynamicHoseMesh.normals = hoseNormals;
        dynamicHoseMesh.RecalculateBounds();
    }

    private void CreatePlacementOutlineVisual()
    {
        placementOutlineRoot = new GameObject("FireExtinguisher_PlacementOutline");
        placementOutlineRoot.transform.SetParent(transform.parent, false);
        placementOutlineRoot.transform.SetPositionAndRotation(initialPlacementPosition, initialPlacementRotation);
        placementOutlineRoot.transform.localScale = transform.localScale;

        Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        placementOutlineMaterial = new Material(shader) { name = "ExtinguisherPlacementOutlineMat" };
        if (placementOutlineMaterial.HasProperty("_Surface"))
        {
            placementOutlineMaterial.SetFloat("_Surface", 1f);
        }
        if (placementOutlineMaterial.HasProperty("_Blend"))
        {
            placementOutlineMaterial.SetFloat("_Blend", 0f);
        }
        if (placementOutlineMaterial.HasProperty("_SrcBlend"))
        {
            placementOutlineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        }
        if (placementOutlineMaterial.HasProperty("_DstBlend"))
        {
            placementOutlineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        }
        if (placementOutlineMaterial.HasProperty("_ZWrite"))
        {
            placementOutlineMaterial.SetInt("_ZWrite", 0);
        }

        placementOutlineMaterial.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        placementOutlineMaterial.EnableKeyword("_EMISSION");
        placementOutlineMaterial.renderQueue = 3000;

        Color ghostColor = highlightColor;
        ghostColor.a = 0.35f;
        if (placementOutlineMaterial.HasProperty(OutlineBaseColorId))
        {
            placementOutlineMaterial.SetColor(OutlineBaseColorId, ghostColor);
        }
        if (placementOutlineMaterial.HasProperty(OutlineColorId))
        {
            placementOutlineMaterial.SetColor(OutlineColorId, ghostColor);
        }
        if (placementOutlineMaterial.HasProperty(OutlineEmissionColorId))
        {
            placementOutlineMaterial.SetColor(OutlineEmissionColorId, highlightColor * highlightEmissionIntensity);
        }

        MeshFilter[] filters = GetComponentsInChildren<MeshFilter>(true);
        for (int i = 0; i < filters.Length; i++)
        {
            MeshFilter srcFilter = filters[i];
            if (srcFilter == null || srcFilter.sharedMesh == null)
            {
                continue;
            }

            if (dynamicHoseRenderer != null && srcFilter.gameObject == dynamicHoseRenderer.gameObject)
            {
                continue;
            }

            if (pinGrabbable != null && srcFilter.transform.IsChildOf(pinGrabbable.transform))
            {
                continue;
            }

            GameObject part = new GameObject(srcFilter.gameObject.name + "_Outline");
            part.transform.SetParent(placementOutlineRoot.transform, false);
            part.transform.localPosition = transform.InverseTransformPoint(srcFilter.transform.position);
            part.transform.localRotation = Quaternion.Inverse(transform.rotation) * srcFilter.transform.rotation;

            Vector3 srcLossy = srcFilter.transform.lossyScale;
            Vector3 rootLossy = transform.lossyScale;
            part.transform.localScale = new Vector3(
                Mathf.Abs(rootLossy.x) > 1e-5f ? srcLossy.x / rootLossy.x : srcLossy.x,
                Mathf.Abs(rootLossy.y) > 1e-5f ? srcLossy.y / rootLossy.y : srcLossy.y,
                Mathf.Abs(rootLossy.z) > 1e-5f ? srcLossy.z / rootLossy.z : srcLossy.z);

            MeshFilter dstFilter = part.AddComponent<MeshFilter>();
            dstFilter.sharedMesh = srcFilter.sharedMesh;

            MeshRenderer dstRenderer = part.AddComponent<MeshRenderer>();
            int matCount = 1;
            if (srcFilter.TryGetComponent(out MeshRenderer srcRenderer) && srcRenderer.sharedMaterials.Length > 0)
            {
                matCount = srcRenderer.sharedMaterials.Length;
            }

            Material[] ghostMats = new Material[matCount];
            for (int m = 0; m < matCount; m++)
            {
                ghostMats[m] = placementOutlineMaterial;
            }

            dstRenderer.sharedMaterials = ghostMats;
            dstRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            dstRenderer.receiveShadows = false;
        }

        placementOutlineRoot.SetActive(false);
    }

    private void UpdatePlacementOutlinePulse()
    {
        if (!placementOutlineActive || placementOutlineMaterial == null)
        {
            return;
        }

        float pulse = 0.7f + 0.3f * Mathf.Sin(Time.time * 4f);
        if (placementOutlineMaterial.HasProperty(OutlineEmissionColorId))
        {
            placementOutlineMaterial.SetColor(OutlineEmissionColorId, highlightColor * (highlightEmissionIntensity * pulse));
        }
    }

    private static Vector3 EvaluateCubicBezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return (u * u * u) * p0
             + (3f * u * u * t) * p1
             + (3f * u * t * t) * p2
             + (t * t * t) * p3;
    }

    private static Vector3 EvaluateCubicBezierTangent(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float u = 1f - t;
        return 3f * u * u * (p1 - p0)
             + 6f * u * t * (p2 - p1)
             + 3f * t * t * (p3 - p2);
    }

    private static void SetBehavioursEnabled(Behaviour[] behaviours, bool enabledState)
    {
        if (behaviours == null)
        {
            return;
        }

        for (int i = 0; i < behaviours.Length; i++)
        {
            if (behaviours[i] != null)
            {
                behaviours[i].enabled = enabledState;
            }
        }
    }

    private static void FitBoxColliderToMesh(GameObject target, float minWorldSize)
    {
        BoxCollider box = target.GetComponent<BoxCollider>();
        MeshFilter meshFilter = target.GetComponent<MeshFilter>();
        if (box == null || meshFilter == null || meshFilter.sharedMesh == null)
        {
            return;
        }

        Bounds bounds = meshFilter.sharedMesh.bounds;
        Vector3 lossy = target.transform.lossyScale;
        float minX = Mathf.Abs(lossy.x) > 1e-4f ? minWorldSize / Mathf.Abs(lossy.x) : minWorldSize;
        float minY = Mathf.Abs(lossy.y) > 1e-4f ? minWorldSize / Mathf.Abs(lossy.y) : minWorldSize;
        float minZ = Mathf.Abs(lossy.z) > 1e-4f ? minWorldSize / Mathf.Abs(lossy.z) : minWorldSize;

        box.center = bounds.center;
        box.size = new Vector3(
            Mathf.Max(bounds.size.x, minX),
            Mathf.Max(bounds.size.y, minY),
            Mathf.Max(bounds.size.z, minZ)
        );
    }

#if UNITY_EDITOR
    [InitializeOnLoadMethod]
    private static void RegisterStaticFlagsGuard()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        EditorApplication.delayCall += ClearStaticFlagsInOpenScenes;
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode)
        {
            ClearStaticFlagsInOpenScenes();
        }
    }

    private static void ClearStaticFlagsInOpenScenes()
    {
        FireExtinguisherController[] controllers = FindObjectsByType<FireExtinguisherController>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None
        );

        for (int i = 0; i < controllers.Length; i++)
        {
            if (controllers[i] != null)
            {
                controllers[i].ClearHierarchyStaticFlags();
            }
        }
    }

    private void OnValidate()
    {
        if (!Application.isPlaying)
        {
            ClearHierarchyStaticFlags();
        }
    }

    private void ClearHierarchyStaticFlags()
    {
        bool changed = false;
        Transform[] children = GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            GameObject go = children[i].gameObject;
            if (GameObjectUtility.GetStaticEditorFlags(go) != 0)
            {
                GameObjectUtility.SetStaticEditorFlags(go, 0);
                EditorUtility.SetDirty(go);
                changed = true;
            }
        }

        if (changed && gameObject.scene.IsValid())
        {
            EditorSceneManager.MarkSceneDirty(gameObject.scene);
        }
    }
#endif
}
