using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.Locomotion;
using Oculus.Interaction.Surfaces;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// Orchestrates the 6-step guided VR Fire Safety training flow:
/// 1. Welcome Panel -> Start/Continue -> starts warehouse fire & shows Fire Type panel (Step02).
/// 2. Step02 Continue -> shows Fire Alarm prompt (Step03) & highlights fire_alarm_glass1.
/// 3. Player presses fire_alarm_glass1 -> turns off alarm highlight & unlocks Step03 Continue.
/// 4. Step03 Continue -> shows Extinguisher pickup panel (Step04) & highlights FireExtinguisher.
///    Picking up extinguisher turns off its highlight & unlocks Step04 Continue.
/// 5. Step04 Continue -> shows Step05 (PASS pictorial, stays visible) & immediately starts PASS
///    highlights (5.1 Pin -> 5.2 Handle -> 5.3 Nozzle & Spray). After fire is extinguished,
///    Step05 Continue unlocks; clicking Continue closes Step05 and shows Completion panel.
/// 6. Completion panel -> Complete closes it.
/// </summary>
public class FireSafetySequenceManager : MonoBehaviour
{
    public enum TrainingStep
    {
        Welcome = 1,
        FireType = 2,
        FireAlarm = 3,
        PickExtinguisher = 4,
        PassPictorial = 5,
        PassActive = 6,
        Completed = 7,
        Finished = 8
    }

    [Header("UI Root & Panels")]
    [SerializeField] private Transform uiCanvasRoot;
    [SerializeField] private GameObject welcomePanel;
    [SerializeField] private Button welcomeContinueButton;
    [SerializeField] private GameObject step02Panel;
    [SerializeField] private Button step02ContinueButton;
    [SerializeField] private GameObject step03Panel;
    [SerializeField] private Button step03ContinueButton;
    [SerializeField] private GameObject step04Panel;
    [SerializeField] private Button step04ContinueButton;
    [SerializeField] private GameObject step05Panel;
    [SerializeField] private Button step05ContinueButton;
    [SerializeField] private GameObject completionPanel;
    [SerializeField] private Button completionCompleteButton;

    [Header("Scene Objects")]
    [SerializeField] private GameObject fireObject;
    [SerializeField] private GameObject fireAlarmGlass;
    [SerializeField] private PointableElement fireAlarmPointable;
    [SerializeField] private AudioSource fireAlarmAudioSource;
    [SerializeField] private FireExtinguisherController extinguisherController;

    [Header("Alarm Touch Fallback")]
    [SerializeField] private float alarmTouchRadius = 0.08f;

    private TrainingStep currentStep = TrainingStep.Welcome;
    private bool alarmPressed;
    private bool extinguisherPicked;
    private bool fireExtinguishedInStep5;
    private bool extinguisherPlacedAtEnding;

    private FireExtinguisherController.PartHighlight fireAlarmHighlight;
    private Collider fireAlarmCollider;
    private readonly List<Behaviour> fireAlarmInteractables = new List<Behaviour>();
    private readonly List<Transform> playerHandTransforms = new List<Transform>();

    public TrainingStep CurrentStep => currentStep;

    private void Awake()
    {
        DisableWallPenetrationTunneling();
        EnsureEnvironmentFloorCollider();
        EnsureAntiAliasingSettings();
        ResolveUiReferences();
        CollectFireAlarmComponents();

        Color hlColor = extinguisherController != null
            ? extinguisherController.HighlightColor
            : new Color(0.15f, 1f, 0.25f, 1f);
        float hlIntensity = extinguisherController != null
            ? extinguisherController.HighlightEmissionIntensity
            : 2.0f;

        fireAlarmHighlight = new FireExtinguisherController.PartHighlight(fireAlarmGlass, hlColor, hlIntensity);

        RegisterButtonHandlers();
        EnterInitialWelcomeState();
    }

    private void Start()
    {
        CollectPlayerHands();
    }

    private void OnEnable()
    {
        if (fireAlarmPointable != null)
        {
            fireAlarmPointable.WhenPointerEventRaised += OnFireAlarmPointerEvent;
        }
    }

    private void OnDisable()
    {
        if (fireAlarmPointable != null)
        {
            fireAlarmPointable.WhenPointerEventRaised -= OnFireAlarmPointerEvent;
        }
    }

    private void OnDestroy()
    {
        fireAlarmHighlight?.Dispose();
    }

    private void Update()
    {
        if (currentStep == TrainingStep.FireAlarm && !alarmPressed)
        {
            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * 4f);
            fireAlarmHighlight?.UpdatePulse(pulse);

            if (CheckAlarmPhysicalTouchOrHotkey())
            {
                CompleteFireAlarmStep();
            }
        }
        else if (currentStep == TrainingStep.PickExtinguisher && !extinguisherPicked)
        {
            if (extinguisherController != null &&
                (extinguisherController.IsExtinguisherGrabbed || extinguisherController.HasExtinguisherBeenGrabbed))
            {
                CompleteExtinguisherPickupStep();
            }
        }
        else if (currentStep == TrainingStep.PassActive && !fireExtinguishedInStep5)
        {
            if (extinguisherController != null && extinguisherController.IsFireExtinguished)
            {
                UnlockStep05ContinueAfterExtinguish();
            }
        }
        else if ((currentStep == TrainingStep.Completed || currentStep == TrainingStep.Finished) && !extinguisherPlacedAtEnding)
        {
            if (extinguisherController != null &&
                extinguisherController.IsFireExtinguished &&
                !extinguisherController.IsExtinguisherGrabbed)
            {
                extinguisherController.SnapAndLockAtEndingPose();
                extinguisherPlacedAtEnding = true;
            }
        }
    }

    private void EnterInitialWelcomeState()
    {
        currentStep = TrainingStep.Welcome;
        alarmPressed = false;
        extinguisherPicked = false;
        fireExtinguishedInStep5 = false;
        extinguisherPlacedAtEnding = false;

        SetActiveSafe(fireObject, false);
        SetPanelVisible(welcomePanel, true);
        SetPanelVisible(step02Panel, false);
        SetPanelVisible(step03Panel, false);
        SetPanelVisible(step04Panel, false);
        SetPanelVisible(step05Panel, false);
        SetPanelVisible(completionPanel, false);

        SetActiveSafe(step03ContinueButton != null ? step03ContinueButton.gameObject : null, false);
        SetActiveSafe(step04ContinueButton != null ? step04ContinueButton.gameObject : null, false);
        SetActiveSafe(step05ContinueButton != null ? step05ContinueButton.gameObject : null, false);

        fireAlarmHighlight?.SetHighlighted(false);
        SetBehavioursEnabled(fireAlarmInteractables, false);
        StopFireAlarmAudio();
        extinguisherController?.SetExtinguisherBodyHighlighted(false);
        extinguisherController?.SetPlacementOutlineActive(false);
    }

    public void OnWelcomeContinueClicked()
    {
        if (currentStep != TrainingStep.Welcome)
        {
            return;
        }

        currentStep = TrainingStep.FireType;
        SetPanelVisible(welcomePanel, false);
        SetActiveSafe(fireObject, true);
        SetPanelVisible(step02Panel, true);
    }

    public void OnStep02ContinueClicked()
    {
        if (currentStep != TrainingStep.FireType)
        {
            return;
        }

        currentStep = TrainingStep.FireAlarm;
        SetPanelVisible(step02Panel, false);
        SetPanelVisible(step03Panel, true);
        SetActiveSafe(step03ContinueButton != null ? step03ContinueButton.gameObject : null, false);

        if (!alarmPressed)
        {
            SetBehavioursEnabled(fireAlarmInteractables, true);
            fireAlarmHighlight?.SetHighlighted(true);
        }
        else
        {
            AdvanceFromStep03ToStep04();
        }
    }

    public void OnStep03ContinueClicked()
    {
        if (currentStep != TrainingStep.FireAlarm || !alarmPressed)
        {
            return;
        }

        AdvanceFromStep03ToStep04();
    }

    public void OnStep04ContinueClicked()
    {
        if (currentStep != TrainingStep.PickExtinguisher || !extinguisherPicked)
        {
            return;
        }

        AdvanceFromStep04ToStep05();
    }

    public void OnStep05ContinueClicked()
    {
        if (currentStep != TrainingStep.PassActive || !fireExtinguishedInStep5)
        {
            return;
        }

        ShowCompletionStep();
    }

    private void AdvanceFromStep03ToStep04()
    {
        currentStep = TrainingStep.PickExtinguisher;
        SetPanelVisible(step03Panel, false);
        SetPanelVisible(step04Panel, true);
        SetActiveSafe(step04ContinueButton != null ? step04ContinueButton.gameObject : null, false);

        bool alreadyGrabbed = extinguisherController != null &&
            (extinguisherController.IsExtinguisherGrabbed || extinguisherController.HasExtinguisherBeenGrabbed);

        if (alreadyGrabbed)
        {
            CompleteExtinguisherPickupStep();
        }
        else
        {
            extinguisherController?.SetExtinguisherBodyHighlighted(true);
        }
    }

    private void AdvanceFromStep04ToStep05()
    {
        currentStep = TrainingStep.PassActive;
        fireExtinguishedInStep5 = extinguisherController != null && extinguisherController.IsFireExtinguished;

        SetPanelVisible(step04Panel, false);
        SetPanelVisible(step05Panel, true);
        SetActiveSafe(step05ContinueButton != null ? step05ContinueButton.gameObject : null, false);

        extinguisherController?.StartPassSequence();

        if (fireExtinguishedInStep5)
        {
            ShowCompletionStep();
        }
    }

    public void ShowCompletionStep()
    {
        if (currentStep == TrainingStep.Completed || currentStep == TrainingStep.Finished)
        {
            return;
        }

        StopFireAlarmAudio();
        currentStep = TrainingStep.Completed;
        SetPanelVisible(step05Panel, false);
        SetPanelVisible(completionPanel, true);

        extinguisherPlacedAtEnding = false;
        extinguisherController?.SetPlacementOutlineActive(false);
    }

    private void UnlockStep05ContinueAfterExtinguish()
    {
        if (fireExtinguishedInStep5)
        {
            return;
        }

        fireExtinguishedInStep5 = true;
        ShowCompletionStep();
    }

    public void OnCompletionClicked()
    {
        if (currentStep != TrainingStep.Completed)
        {
            return;
        }

        if (!extinguisherPlacedAtEnding && extinguisherController != null)
        {
            extinguisherController.SnapAndLockAtEndingPose();
            extinguisherPlacedAtEnding = true;
        }

        currentStep = TrainingStep.Finished;
        SetPanelVisible(completionPanel, false);
    }

    private void OnFireAlarmPointerEvent(PointerEvent evt)
    {
        if (evt.Type == PointerEventType.Select && currentStep == TrainingStep.FireAlarm && !alarmPressed)
        {
            CompleteFireAlarmStep();
        }
    }

    private void CompleteFireAlarmStep()
    {
        if (alarmPressed)
        {
            return;
        }

        alarmPressed = true;
        fireAlarmHighlight?.SetHighlighted(false);
        SetBehavioursEnabled(fireAlarmInteractables, false);

        if (fireAlarmAudioSource != null && !fireAlarmAudioSource.isPlaying)
        {
            fireAlarmAudioSource.Play();
        }

        if (currentStep == TrainingStep.FireAlarm)
        {
            AdvanceFromStep03ToStep04();
        }
    }

    private void StopFireAlarmAudio()
    {
        if (fireAlarmAudioSource != null && fireAlarmAudioSource.isPlaying)
        {
            fireAlarmAudioSource.Stop();
        }
    }

    private void CompleteExtinguisherPickupStep()
    {
        if (extinguisherPicked)
        {
            return;
        }

        extinguisherPicked = true;
        extinguisherController?.SetExtinguisherBodyHighlighted(false);

        if (currentStep == TrainingStep.PickExtinguisher)
        {
            AdvanceFromStep04ToStep05();
        }
    }

    private bool CheckAlarmPhysicalTouchOrHotkey()
    {
        if (Input.GetKeyDown(KeyCode.E))
        {
            return true;
        }

        if (fireAlarmCollider == null || playerHandTransforms.Count == 0)
        {
            return false;
        }

        float radiusSq = alarmTouchRadius * alarmTouchRadius;
        for (int i = 0; i < playerHandTransforms.Count; i++)
        {
            Transform hand = playerHandTransforms[i];
            if (hand == null || !hand.gameObject.activeInHierarchy)
            {
                continue;
            }

            Vector3 closest = fireAlarmCollider.ClosestPoint(hand.position);
            if ((hand.position - closest).sqrMagnitude <= radiusSq)
            {
                return true;
            }
        }

        return false;
    }

    private void ResolveUiReferences()
    {
        if (uiCanvasRoot == null)
        {
            return;
        }

        if (welcomePanel == null)
        {
            Transform found = uiCanvasRoot.Find("Welcome Panel") ?? uiCanvasRoot.Find("Onboarding Main");
            if (found != null)
            {
                welcomePanel = found.gameObject;
            }
        }

        if (welcomeContinueButton == null && welcomePanel != null)
        {
            Transform btn = welcomePanel.transform.Find("Description Panel/Continue") ?? welcomePanel.transform.Find("Continue");
            welcomeContinueButton = btn != null
                ? btn.GetComponent<Button>()
                : welcomePanel.GetComponentInChildren<Button>(true);
        }
    }

    private void RegisterButtonHandlers()
    {
        BindSingleClick(welcomeContinueButton, OnWelcomeContinueClicked);
        BindSingleClick(step02ContinueButton, OnStep02ContinueClicked);
        BindSingleClick(step03ContinueButton, OnStep03ContinueClicked);
        BindSingleClick(step04ContinueButton, OnStep04ContinueClicked);
        BindSingleClick(step05ContinueButton, OnStep05ContinueClicked);
        BindSingleClick(completionCompleteButton, OnCompletionClicked);
    }

    private static void BindSingleClick(Button button, UnityEngine.Events.UnityAction action)
    {
        if (button == null || action == null)
        {
            return;
        }

        button.onClick.RemoveListener(action);
        button.onClick.AddListener(action);
    }

    private void CollectFireAlarmComponents()
    {
        fireAlarmInteractables.Clear();
        if (fireAlarmGlass == null)
        {
            return;
        }

        fireAlarmCollider = fireAlarmGlass.GetComponent<Collider>();
        if (fireAlarmPointable == null)
        {
            fireAlarmPointable = fireAlarmGlass.GetComponent<PointableElement>();
        }
        if (fireAlarmAudioSource == null)
        {
            fireAlarmAudioSource = fireAlarmGlass.GetComponentInChildren<AudioSource>(true);
        }

        Behaviour[] behaviours = fireAlarmGlass.GetComponents<Behaviour>();
        for (int i = 0; i < behaviours.Length; i++)
        {
            if (behaviours[i] is IInteractableView)
            {
                fireAlarmInteractables.Add(behaviours[i]);
            }
        }

        if (fireAlarmGlass.TryGetComponent(out PlaneSurface alarmPlane))
        {
            Vector3 referencePos = uiCanvasRoot != null ? uiCanvasRoot.position : Vector3.zero;
            Vector3 toRoom = referencePos - fireAlarmGlass.transform.position;
            if (toRoom.sqrMagnitude > 1e-4f)
            {
                alarmPlane.Facing = Vector3.Dot(fireAlarmGlass.transform.forward, toRoom) >= 0f
                    ? PlaneSurface.NormalFacing.Forward
                    : PlaneSurface.NormalFacing.Backward;
            }
            alarmPlane.DoubleSided = true;
        }
    }

    private void CollectPlayerHands()
    {
        playerHandTransforms.Clear();
        PokeInteractor[] pokeInteractors = FindObjectsByType<PokeInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < pokeInteractors.Length; i++)
        {
            if (pokeInteractors[i] != null && !playerHandTransforms.Contains(pokeInteractors[i].transform))
            {
                playerHandTransforms.Add(pokeInteractors[i].transform);
            }
        }

        OVRCameraRig[] rigs = FindObjectsByType<OVRCameraRig>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < rigs.Length; i++)
        {
            OVRCameraRig rig = rigs[i];
            if (rig == null)
            {
                continue;
            }

            if (rig.leftHandAnchor != null && !playerHandTransforms.Contains(rig.leftHandAnchor))
            {
                playerHandTransforms.Add(rig.leftHandAnchor);
            }
            if (rig.rightHandAnchor != null && !playerHandTransforms.Contains(rig.rightHandAnchor))
            {
                playerHandTransforms.Add(rig.rightHandAnchor);
            }
        }
    }

    private static void SetPanelVisible(GameObject panel, bool visible)
    {
        if (panel == null)
        {
            return;
        }

        if (visible)
        {
            Transform desc = panel.transform.Find("Description Panel");
            if (desc != null && !desc.gameObject.activeSelf)
            {
                desc.gameObject.SetActive(true);
            }
        }

        if (panel.activeSelf != visible)
        {
            panel.SetActive(visible);
        }
    }

    private static void SetActiveSafe(GameObject target, bool active)
    {
        if (target != null && target.activeSelf != active)
        {
            target.SetActive(active);
        }
    }

    private static void SetBehavioursEnabled(List<Behaviour> behaviours, bool enabledState)
    {
        for (int i = 0; i < behaviours.Count; i++)
        {
            if (behaviours[i] != null)
            {
                behaviours[i].enabled = enabledState;
            }
        }
    }

    private static void DisableWallPenetrationTunneling()
    {
        WallPenetrationTunneling[] wallTunneling = FindObjectsByType<WallPenetrationTunneling>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < wallTunneling.Length; i++)
        {
            if (wallTunneling[i] != null)
            {
                wallTunneling[i].enabled = false;
                wallTunneling[i].gameObject.SetActive(false);
            }
        }

        Transform[] allTransforms = FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < allTransforms.Length; i++)
        {
            Transform t = allTransforms[i];
            if (t == null)
            {
                continue;
            }

            if (t.name == "WallPenetrationTunneling" || t.name == "TunnelingEffectOccluder")
            {
                t.gameObject.SetActive(false);
            }
        }
    }

    private static void EnsureEnvironmentFloorCollider()
    {
        GameObject floorObj = GameObject.Find("Office_room_004");
        if (floorObj == null)
        {
            MeshRenderer[] renderers = FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer mr = renderers[i];
                if (mr != null && mr.sharedMaterial != null && mr.sharedMaterial.name.Contains("OfficeFloor"))
                {
                    floorObj = mr.gameObject;
                    break;
                }
            }
        }

        if (floorObj == null)
        {
            return;
        }

        Collider[] existing = floorObj.GetComponents<Collider>();
        bool hasSolidCollider = false;
        for (int i = 0; i < existing.Length; i++)
        {
            if (existing[i] != null && !existing[i].isTrigger)
            {
                hasSolidCollider = true;
                break;
            }
        }

        if (!hasSolidCollider && floorObj.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
        {
            Bounds meshBounds = mf.sharedMesh.bounds;
            BoxCollider floorBox = floorObj.AddComponent<BoxCollider>();
            floorBox.isTrigger = false;

            // Keep top surface flush with the visible floor planks and thicken downward so items never tunnel through.
            Vector3 localUp = floorObj.transform.InverseTransformDirection(Vector3.up);
            if (localUp.sqrMagnitude < 1e-4f)
            {
                localUp = Vector3.forward;
            }
            localUp.Normalize();

            const float floorThickness = 0.25f;
            Vector3 size = meshBounds.size;
            Vector3 absUp = new Vector3(Mathf.Abs(localUp.x), Mathf.Abs(localUp.y), Mathf.Abs(localUp.z));
            if (absUp.x >= absUp.y && absUp.x >= absUp.z)
            {
                size.x = Mathf.Max(size.x, floorThickness);
            }
            else if (absUp.y >= absUp.x && absUp.y >= absUp.z)
            {
                size.y = Mathf.Max(size.y, floorThickness);
            }
            else
            {
                size.z = Mathf.Max(size.z, floorThickness);
            }

            floorBox.size = size;
            floorBox.center = meshBounds.center - localUp * (floorThickness * 0.5f);
            floorBox.sharedMaterial = FireExtinguisherController.CreateZeroBounceMaterial("EnvironmentFloorMat");
        }
    }

    private static void EnsureAntiAliasingSettings()
    {
        QualitySettings.antiAliasing = 4;

        if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urpAsset)
        {
            urpAsset.msaaSampleCount = 4;
            if (urpAsset.renderScale < 1f)
            {
                urpAsset.renderScale = 1f;
            }
        }

        Camera[] cameras = FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        for (int i = 0; i < cameras.Length; i++)
        {
            if (cameras[i] != null)
            {
                cameras[i].allowMSAA = true;
            }
        }
    }
}
