using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TMPro;
using Unity.VisualScripting;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.SceneManagement;

public class GazeIMUEyeTrackingManager : MonoBehaviour
{
    public Transform Origin;
    public GameObject SpotLight;

    [Header("Debug Display")]
    public bool showInputStatus = true;
    private float statusUpdateInterval = 0.1f;

    // Combine eye gaze data
    private Vector3 combineEyeGazeVector;
    private Vector3 combineEyeGazeOriginOffset;
    private Vector3 combineEyeGazeOrigin;

    private Matrix4x4 headPoseMatrix;
    private Matrix4x4 originPoseMatrix;

    private Vector3 combineEyeGazeVectorInWorldSpace;
    private Vector3 combineEyeGazeOriginInWorldSpace;

    private bool support = false;
    private EyeTrackingMode[] eyeTrackingModes;

    private bool hasValidGazeRay = false;
    private bool currentTracking = false;

    private Vector3 LastInputOriginWorld = Vector3.zero;
    private Vector3 LastInputDirectionWorld = Vector3.forward;
    private bool HasLastInputRay = false;

    private float nextStatusUpdateTime = 0f;
    private string lastFailureReason = "";
    private int gazeFailCount = 0;

    private bool warnedSpotLightMissing = false;
    private bool warnedMainCameraMissing = false;

    public Transform HandTransform;
    private bool ExperimentPreparing = false;

    private string Test1CurrentInputHandForLog = "None/无";
    private string Test1CurrentHandRoleForLog = "None/无";
    private string Test1CurrentGestureNameForLog = "None/无";

    private void Start()
    {
        combineEyeGazeOriginOffset = Vector3.zero;
        combineEyeGazeVector = Vector3.zero;
        combineEyeGazeOrigin = Vector3.zero;

        InitializeEyeTracking();
        InitializeDwell();

        EnsureDefaultTestScene();
        InitializeDefaultTechnique();

        //OnButtonClick_Build_Test2_Scene();
    }

    private void OnEnable()
    {
        UdpGestureReceiver.GestureReceivedWithLatency += OnUdpGestureReceivedWithLatency;
    }

    private void OnDisable()
    {
        UdpGestureReceiver.GestureReceivedWithLatency -= OnUdpGestureReceivedWithLatency;
    }

    private void InitializeEyeTracking()
    {
        if (Origin == null)
        {
            string message = "[GazeRI][EyeTracking] Origin is not assigned.";
            Debug.LogError(message);
            UpdateDebugStatus(message);
            return;
        }

        originPoseMatrix = Origin.localToWorldMatrix;

        eyeTrackingModes = new EyeTrackingMode[3];
        Array.Fill(eyeTrackingModes, EyeTrackingMode.PXR_ETM_NONE);

        int supportModesCount = 0;

        PXR_MotionTracking.GetEyeTrackingSupported(
            ref support,
            ref supportModesCount,
            ref eyeTrackingModes
        );

        Debug.Log(
            "[GazeRI][EyeTracking] Support: " + support +
            ", supported mode count: " + supportModesCount
        );

        if (support)
        {
            EyeTrackingStartInfo eyeTrackingStartInfo = new EyeTrackingStartInfo();

            // 保持你已经测试成功的写法，不额外改动
            eyeTrackingStartInfo.needCalibration = 1;
            eyeTrackingStartInfo.mode = EyeTrackingMode.PXR_ETM_BOTH;

            TrackingStateCode startState =
                (TrackingStateCode)PXR_MotionTracking.StartEyeTracking(ref eyeTrackingStartInfo);

            Debug.Log("[GazeRI][EyeTracking] StartEyeTracking result: " + startState);

            UpdateDebugStatus(
                "Eye tracking initialized\n" +
                "Support: " + support + "\n" +
                "Start: " + startState
            );
        }
        else
        {
            Debug.LogWarning("[GazeRI][EyeTracking] Eye tracking is not supported. Camera input will be used.");
            UpdateDebugStatus(
                "Eye tracking is not supported.\n" +
                "Camera input will be used."
            );
        }
    }

    private void Update()
    {
        if (!support)
        {
            hasValidGazeRay = false;

            Vector3 cameraOrigin;
            Vector3 cameraDirection;

            if (!TryGetCameraInput(out cameraOrigin, out cameraDirection))
            {
                UpdateDebugStatus(
                    "Input: Failed\n" +
                    "Eye tracking is not supported.\n" +
                    "Camera.main is unavailable.\n" +
                    "Frame: " + Time.frameCount
                );

                return;
            }

            UpdateSpotLight(cameraOrigin, cameraDirection);
            UpdateCameraInputStatus(cameraOrigin, cameraDirection);

            // 后续如果接交互逻辑，这里传入 camera 输入
            UpdateCurrentInteraction(cameraOrigin, cameraDirection);

            return;
        }

        hasValidGazeRay = TryUpdateGazeRay();

        if (!hasValidGazeRay)
        {
            gazeFailCount++;

            UpdateDebugStatus(
                "Input: Eye Tracking Failed\n" +
                "Technique: " + GetCurrentTechniqueName() + "\n" +
                "Scene: " + GetCurrentTestSceneName() + "\n" +
                "Reason: " + lastFailureReason + "\n" +
                "Fail Count: " + gazeFailCount + "\n" +
                "Frame: " + Time.frameCount
            );

            return;
        }

        UpdateSpotLight(combineEyeGazeOriginInWorldSpace, combineEyeGazeVectorInWorldSpace);
        UpdateEyeTrackingInputStatus();

        // 后续你的 SphereCast / Dwell / EyeShadow 都从这里继续接
        UpdateCurrentInteraction(combineEyeGazeOriginInWorldSpace, combineEyeGazeVectorInWorldSpace);
    }

    private void UpdateCurrentInteraction(Vector3 inputOrigin, Vector3 inputDirection)
    {
        LastInputOriginWorld = inputOrigin;
        LastInputDirectionWorld = inputDirection;

        if (LastInputDirectionWorld.sqrMagnitude > 0.0001f)
        {
            LastInputDirectionWorld.Normalize();
            HasLastInputRay = true;
        }
        else
        {
            HasLastInputRay = false;
        }

        if (ExperimentPreparing)
        {
            ClearDwellTargetState();
            ClearEyeShadowState();
            return;
        }

        UpdateTest1FrameData();
        UpdateTest2FrameData();

        UpdateEyeShadowVirtualClutchDisappear();
        UpdateTest2HeldPreviewTransform();

        if (Active_Function_Option_Menu)
        {
            Update_Function_Option_Menu(inputOrigin, inputDirection);

            if (Function_Option_Block_Target_Selection)
            {
                return;
            }
        }

        bool hasActiveTechnique =
            GazeDwell ||
            EyeShadow ||
            GazeIMU ||
            GazeHand;

        if (!hasActiveTechnique)
        {
            return;
        }

        if (Test1Build)
        {
            if (GazeDwell)
            {
                DwellTest1SelectTargetSystem(inputOrigin, inputDirection, DwellSelectTimeLength);
            }
            else if (GazeIMU || GazeHand)
            {
                DwellTest1SelectTargetSystem(inputOrigin, inputDirection, GazeGestureActivateTimeLength);
            }
            else if (EyeShadow)
            {
                EyeShadowTest1SelectTargetSystem(inputOrigin, inputDirection);
            }
        }
        else if (Test2Build)
        {
            if (GazeDwell)
            {
                DwellTest2SelectTargetSystem(
                    inputOrigin,
                    inputDirection,
                    Test2DwellSelectTimeLength
                );
            }
            else if (GazeIMU)
            {
                DwellTest2SelectItemOrPlatformForIMUSystem(
                    inputOrigin,
                    inputDirection,
                    GazeGestureActivateTimeLength
                );
            }
            else if (GazeHand)
            {
                DwellTest2SelectItemOrPlatformForGestureSystem(
                    inputOrigin,
                    inputDirection,
                    GazeGestureActivateTimeLength
                );
            }
            else if (EyeShadow)
            {
                EyeShadowTest2SelectTargetSystem(
                    inputOrigin,
                    inputDirection
                );
            }
        }
    }

    private bool TryUpdateGazeRay()
    {
        // 保持你当前测试成功的写法
        EyeTrackingState eyeTrackingState = new EyeTrackingState();
        PXR_MotionTracking.GetEyeTrackingState(ref currentTracking, ref eyeTrackingState);

        EyeTrackingDataGetInfo info = new EyeTrackingDataGetInfo();
        info.displayTime = 0;
        info.flags =
            EyeTrackingDataGetFlags.PXR_EYE_DEFAULT |
            EyeTrackingDataGetFlags.PXR_EYE_POSITION |
            EyeTrackingDataGetFlags.PXR_EYE_ORIENTATION;

        EyeTrackingData eyeTrackingData = new EyeTrackingData();
        PXR_MotionTracking.GetEyeTrackingData(ref info, ref eyeTrackingData);

        PXR_EyeTracking.GetHeadPosMatrix(out headPoseMatrix);

        bool isSuccess = PXR_EyeTracking.GetCombineEyeGazeVector(out combineEyeGazeVector);

        if (!isSuccess)
        {
            SetFailureReason("GetCombineEyeGazeVector failed.");
            return false;
        }

        PXR_EyeTracking.GetCombineEyeGazePoint(out combineEyeGazeOrigin);

        if (Origin != null)
        {
            originPoseMatrix = Origin.localToWorldMatrix;
        }
        else
        {
            SetFailureReason("Origin is null.");
            return false;
        }

        combineEyeGazeOrigin += combineEyeGazeOriginOffset;

        combineEyeGazeOriginInWorldSpace =
            originPoseMatrix.MultiplyPoint(
                headPoseMatrix.MultiplyPoint(combineEyeGazeOrigin)
            );

        combineEyeGazeVectorInWorldSpace =
            originPoseMatrix.MultiplyVector(
                headPoseMatrix.MultiplyVector(combineEyeGazeVector)
            );

        if (combineEyeGazeVectorInWorldSpace.sqrMagnitude < 0.0001f)
        {
            SetFailureReason("Gaze direction is too small.");
            return false;
        }

        combineEyeGazeVectorInWorldSpace.Normalize();

        lastFailureReason = "";
        return true;
    }

    private bool TryGetCameraInput(out Vector3 originWorld, out Vector3 directionWorld)
    {
        originWorld = Vector3.zero;
        directionWorld = Vector3.forward;

        Camera mainCamera = Camera.main;

        if (mainCamera == null)
        {
            if (!warnedMainCameraMissing)
            {
                Debug.LogWarning("[GazeRI][Input] Camera.main is unavailable.");
                warnedMainCameraMissing = true;
            }

            return false;
        }

        originWorld = mainCamera.transform.position;
        directionWorld = mainCamera.transform.forward.normalized;

        return true;
    }

    private void UpdateCameraInputStatus(Vector3 originWorld, Vector3 directionWorld)
    {
        if (!showInputStatus)
            return;

        if (Time.time < nextStatusUpdateTime)
            return;

        nextStatusUpdateTime = Time.time + statusUpdateInterval;

        string message =
            "Input: Camera\n" +
            "Technique: " + GetCurrentTechniqueName() + "\n" +
            "Scene: " + GetCurrentTestSceneName() + "\n" +
            "Eye Tracking Support: " + support + "\n" +
            "Origin: " + originWorld.ToString("F2") + "\n" +
            "Vector: " + directionWorld.ToString("F2") + "\n" +
            "Frame: " + Time.frameCount;

        UpdateDebugStatus(message);
    }

    private void UpdateSpotLight(Vector3 originWorld, Vector3 directionWorld)
    {
        if (SpotLight == null)
        {
            if (!warnedSpotLightMissing)
            {
                Debug.LogWarning("[GazeRI][Input] SpotLight is not assigned.");
                warnedSpotLightMissing = true;
            }

            return;
        }

        if (directionWorld.sqrMagnitude < 0.0001f)
        {
            Debug.LogWarning("[GazeRI][Input] SpotLight update failed: direction is too small.");
            return;
        }

        SpotLight.transform.position = originWorld;
        SpotLight.transform.rotation = Quaternion.LookRotation(
            directionWorld.normalized,
            Vector3.up
        );
    }

    private void UpdateEyeTrackingInputStatus()
    {
        if (!showInputStatus)
            return;

        if (Time.time < nextStatusUpdateTime)
            return;

        nextStatusUpdateTime = Time.time + statusUpdateInterval;

        string message =
            "Input: Eye Tracking\n" +
            "Technique: " + GetCurrentTechniqueName() + "\n" +
            "Scene: " + GetCurrentTestSceneName() + "\n" +
            "Support: " + support + "\n" +
            "Tracking: " + currentTracking + "\n" +
            "Origin: " + combineEyeGazeOriginInWorldSpace.ToString("F2") + "\n" +
            "Vector: " + combineEyeGazeVectorInWorldSpace.ToString("F2") + "\n" +
            "Frame: " + Time.frameCount;

        UpdateDebugStatus(message);
    }

    private string GetCurrentTechniqueName()
    {
        if (GazeDwell)
            return "Dwell";

        if (GazeIMU)
            return "GazeIMU";

        if (GazeHand)
            return "GazeHand";

        if (EyeShadow)
            return "EyeShadow";

        return "None";
    }

    private string GetCurrentTestSceneName()
    {
        if (Test1Build && Test2Build)
            return "Conflict: Test1 + Test2";

        if (Test1Build)
        {
            if (Test1Begin)
                return "Test1 / Begin";

            return "Test1 / Practice";
        }

        if (Test2Build)
        {
            if (Test2Begin)
                return "Test2 / Begin";

            return "Test2 / Practice";
        }

        return "None";
    }

    private bool IsExperimentLocked()
    {
        return ExperimentPreparing || Test1Begin || Test2Begin;
    }

    private void ShowExperimentInfo(string message)
    {
        if (Test1Build && Test1Info != null)
        {
            Test1Info.text = message;
        }

        if (Test2Build && Test2Info != null)
        {
            Test2Info.text = message;
        }

        Debug.Log("[GazeRI][Experiment] " + message);
    }

    private void UpdateDebugStatus(string message)
    {
        // 调试状态只显示到 InDeviceDebugConsole.statusText
        // TargetTimer 留给后续交互过程使用
        InDeviceDebugConsole.SetStatus(message);
    }

    private void SetFailureReason(string reason)
    {
        if (lastFailureReason != reason)
        {
            Debug.LogWarning("[GazeRI][EyeTracking] Gaze pointer failed: " + reason);
        }

        lastFailureReason = reason;
    }

    /***********************************************************************************************************/
    /*****************************************Gaze Dwell Functions**********************************************/
    /***********************************************************************************************************/
    private Transform SelectedObj;
    private System.DateTime DWELL_START_TIME;
    private float Gaze_Min_Angle = 2f;
    private float GazeHandTest2MinAngle = 4f;
    private bool DwellTargetActivated = false;
    private float CurrentDwellTimeLength = -1f;
    private bool GazeDwell;

    [Header("Dwell")]
    public DwellVisualization dwellRing;
    private bool warnedDwellRingMissing = false;
    private float DwellRingDistance = 4.2f;

    // Test2 only:
    // distance <= 5m is treated as platform/panel interaction
    private float Test2PanelDistanceThreshold = 5.0f;

    // near interaction plane for Test2 platform/panel
    private float Test2PanelInteractionDistance = 1.2f;
    private float DwellSelectTimeLength = 0.8f;
    private float GazeGestureActivateTimeLength = 0.2f;
    private float EyeShadowSelectTimeLength = 0.1f;
    private float EyeShadowVirtualSelectTimeLength = 0.2f;

    // 这两个是给后续 IMU / Hand 手势逻辑预留的 activated target
    private GameObject GazeIMUActivatedObject = null;
    private GameObject GazeHandActivatedObject = null;

    private void InitializeDefaultTechnique()
    {
        string sceneName = SceneManager.GetActiveScene().name;

        GazeDwell = false;
        GazeIMU = false;
        GazeHand = false;
        EyeShadow = false;

        ClearDwellTargetState();
        ClearEyeShadowState();

        if (dwellRing != null)
        {
            dwellRing.DeactivateDwell();
        }

        if (sceneName == "GazeIMUTestEnv")
        {
            GazeDwell = true;
            GazeIMU = false;
            GazeHand = false;
            EyeShadow = false;

            if (dwellRing != null)
            {
                SetDwellRingTime(DwellSelectTimeLength);
                dwellRing.DeactivateDwell();
            }

            Debug.Log("[GazeRI][Technique] Scene = " + sceneName + ", default technique = Dwell");

            if (Test1Info != null)
            {
                Test1Info.text = "Default Technique: Dwell";
            }

            return;
        }

        if (sceneName == "GazeHandTestEnv")
        {
            GazeDwell = false;
            GazeIMU = false;
            GazeHand = true;
            EyeShadow = false;

            if (dwellRing != null)
            {
                SetDwellRingTime(GazeGestureActivateTimeLength);
                dwellRing.DeactivateDwell();
            }

            Debug.Log("[GazeRI][Technique] Scene = " + sceneName + ", default technique = GazeHand");

            if (Test1Info != null)
            {
                Test1Info.text = "Default Technique: GazeHand";
            }

            return;
        }

        GazeDwell = true;
        GazeIMU = false;
        GazeHand = false;
        EyeShadow = false;

        if (dwellRing != null)
        {
            SetDwellRingTime(DwellSelectTimeLength);
            dwellRing.DeactivateDwell();
        }

        Debug.Log("[GazeRI][Technique] Scene = " + sceneName + ", default technique = Dwell fallback");

        if (Test1Info != null)
        {
            Test1Info.text = "Default Technique: Dwell";
        }
    }

    public void OnbuttonClick_Dwell()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Experiment locked.");
            return;
        }

        GazeDwell = true;
        GazeIMU = false;
        GazeHand = false;
        EyeShadow = false;

        ClearDwellTargetState();
        ClearEyeShadowState();

        if (dwellRing != null)
        {
            SetDwellRingTime(DwellSelectTimeLength);
            dwellRing.DeactivateDwell();
        }
    }

    private void InitializeDwell()
    {
        if (dwellRing == null)
        {
            Debug.LogWarning("[GazeRI][Dwell] dwellRing is not assigned.");
            return;
        }

        if (Camera.main != null)
        {
            dwellRing.SetUserCamera(Camera.main.transform);
        }

        dwellRing.ConfigureConfirmDwell(DwellSelectTimeLength);
        dwellRing.DeactivateDwell();

        CurrentDwellTimeLength = DwellSelectTimeLength;
        DwellTargetActivated = false;
    }

    private void DwellTest1SelectTargetSystem(Vector3 Org, Vector3 Vec, float TimeLength)
    {
        GameObject result = null;
        float bestAngle = float.MaxValue;

        if (BaseItems == null || BaseItems.Count == 0)
        {
            ClearDwellTargetState(false);
            return;
        }

        for (int i = 0; i < BaseItems.Count; i++)
        {
            if (BaseItems[i] == null)
                continue;

            Angle_Distance angleDistance = BaseItems[i].GetComponent<Angle_Distance>();

            if (angleDistance == null)
                continue;

            float data = angleDistance.Return_Dis_and_Ang(Org, Vec);

            if (data <= Gaze_Min_Angle && data < bestAngle)
            {
                bestAngle = data;
                result = BaseItems[i];
            }
        }

        if (result == null)
        {
            ClearDwellTargetState(false);
            return;
        }

        if (SelectedObj != null && SelectedObj != result.transform)
        {
            SelectedObj = result.transform;
            DWELL_START_TIME = System.DateTime.Now;
            DwellTargetActivated = false;

            GazeIMUActivatedObject = null;
            GazeHandActivatedObject = null;

            SetDwellRingTime(TimeLength);

            if (dwellRing != null)
            {
                dwellRing.DeactivateDwell();
            }
        }
        else if (SelectedObj == null)
        {
            SelectedObj = result.transform;
            DWELL_START_TIME = System.DateTime.Now;
            DwellTargetActivated = false;

            GazeIMUActivatedObject = null;
            GazeHandActivatedObject = null;

            SetDwellRingTime(TimeLength);
        }

        if (SelectedObj != null)
        {
            Vector3 dwellAnchor = GetDwellCenterAnchorPosition(Org, Vec);
            LastDwellActivationPosition = dwellAnchor;

            if (dwellRing != null)
            {
                dwellRing.UpdateDwell(dwellAnchor);
            }
            else
            {
                if (!warnedDwellRingMissing)
                {
                    Debug.LogWarning("[GazeRI][Dwell] dwellRing is not assigned.");
                    warnedDwellRingMissing = true;
                }
            }

            double time_length = GET_SUB_SECONDS(DWELL_START_TIME, System.DateTime.Now);

            if (!DwellTargetActivated && time_length >= TimeLength)
            {
                DwellTargetActivated = true;

                if (dwellRing != null)
                {
                    dwellRing.ConsumeCompleteSignal();
                }

                OnTest1DwellTargetActivated(Org, Vec, SelectedObj.gameObject);
            }
        }
    }

    private Vector3 GetDwellCenterAnchorPosition(Vector3 Origin, Vector3 Vector)
    {
        if (Vector.sqrMagnitude < 0.0001f)
        {
            return Origin + Vector3.forward * DwellRingDistance;
        }

        return Origin + Vector.normalized * DwellRingDistance;
    }

    private Vector3 GetGazeAnchorAtDistance(
    Vector3 Org,
    Vector3 Vec,
    float distance)
    {
        Vector3 dir = Vec;

        if (dir.sqrMagnitude < 0.0001f && Camera.main != null)
        {
            dir = Camera.main.transform.forward;
        }

        if (dir.sqrMagnitude < 0.0001f)
        {
            dir = Vector3.forward;
        }

        dir.Normalize();

        distance = Mathf.Max(0.2f, distance);

        return Org + dir * distance;
    }

    private bool IsTest2PanelRangeObject(
        GameObject obj,
        Vector3 Org)
    {
        if (!Test2Build)
            return false;

        if (obj == null)
            return false;

        float dis = Vector3.Distance(
            Org,
            GetObjectCenter(obj)
        );

        return dis <= Test2PanelDistanceThreshold;
    }

    private float GetTest2InteractionDistance(
    GameObject obj,
    Vector3 Org)
    {
        return DwellRingDistance;
    }

    private Vector3 GetTest2InteractionAnchor(
        GameObject obj,
        Vector3 Org,
        Vector3 Vec)
    {
        float distance = GetTest2InteractionDistance(obj, Org);

        return GetGazeAnchorAtDistance(
            Org,
            Vec,
            distance
        );
    }

    private Vector3 GetTest2ButtonDwellAnchor(
    GameObject button,
    Vector3 Org,
    Vector3 Vec)
    {
        return GetDwellCenterAnchorPosition(Org, Vec);
    }

    private void SetDwellRingTime(float TimeLength)
    {
        if (dwellRing == null)
            return;

        if (Mathf.Abs(CurrentDwellTimeLength - TimeLength) < 0.001f)
            return;

        CurrentDwellTimeLength = TimeLength;
        dwellRing.ConfigureConfirmDwell(TimeLength);
    }

    private void ClearDwellTargetState()
    {
        ClearDwellTargetState(true);
    }

    private void ClearDwellTargetState(bool clearFunctionOptionMenu)
    {
        if (SelectedObj != null)
        {
            SelectedObj = null;
        }

        DwellTargetActivated = false;
        DWELL_START_TIME = System.DateTime.Now;

        GazeIMUActivatedObject = null;
        GazeHandActivatedObject = null;

        if (dwellRing != null)
        {
            dwellRing.DeactivateDwell();
        }

        if (clearFunctionOptionMenu)
        {
            Clear_Function_Option_Menu_Immediate();
        }
    }

    private void OnTest1DwellTargetActivated(Vector3 Org, Vector3 Vec, GameObject targetObject)
    {     
        if (targetObject == null)
            return;

        if (Test1Begin)
        {
            bool shouldCountActivation = true;

            if (EyeShadow)
            {
                int index = GetTest1TargetIndex(targetObject);

                if (index >= 0 && GetEyeShadowVirtualClutchStateByIndex(index) != null)
                {
                    shouldCountActivation = false;
                }
            }

            if (shouldCountActivation)
            {
                Test1TargetActivationCount++;
            }
        }

        if (GazeDwell)
        {
            if (dwellRing != null)
            {
                dwellRing.DeactivateDwell();
            }

            Display_Function_Option_Menu(
                Org,
                Vec,
                LastDwellActivationPosition,
                targetObject,
                targetObject,
                Test1OptionNames,
                Function_Option_Live_Time,
                DwellSelectTimeLength,
                true,
                false
            );
        }
        else if (EyeShadow)
        {
            if (dwellRing != null)
            {
                dwellRing.DeactivateDwell();
            }

            ActivateTest1EyeShadowVirtualClutch(Org, Vec, targetObject);
        }
        else if (GazeIMU)
        {
            GazeIMUActivatedObject = targetObject;
        }
        else if (GazeHand)
        {
            GazeHandActivatedObject = targetObject;
        }
    }

    //Dwell Timer calculate the seconds
    private double GET_SUB_SECONDS(System.DateTime Stime, System.DateTime Etime)
    {
        System.TimeSpan Sspan = new System.TimeSpan(Stime.Ticks);
        System.TimeSpan Espan = new System.TimeSpan(Etime.Ticks);
        System.TimeSpan SubTimer = Espan.Subtract(Sspan).Duration();
        return SubTimer.TotalSeconds;
    }

    /***********************************************************************************************************/
    /*****************************************EyeShadow Functions***********************************************/
    /***********************************************************************************************************/
    private bool EyeShadow;

    private class EyeShadowVirtualClutchState
    {
        public int index;
        public GameObject originalObject;
        public GameObject virtualObject;
        public System.DateTime selectStartTime;
        public System.DateTime keepTime;
    }

    private List<EyeShadowVirtualClutchState> ActiveEyeShadowVirtualClutchList =
        new List<EyeShadowVirtualClutchState>();

    private float EyeShadowVirtualOffsetAngle = 25f;
    private float EyeShadowVirtualClutchLiveTime = 1.5f;

    public void OnbuttonClick_EyeShadow()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Experiment locked.");
            return;
        }

        GazeDwell = false;
        GazeIMU = false;
        GazeHand = false;
        EyeShadow = true;

        ClearDwellTargetState();
        ClearEyeShadowState();

        if (dwellRing != null)
        {
            SetDwellRingTime(EyeShadowSelectTimeLength);
            dwellRing.DeactivateDwell();
        }
    }

    private void EyeShadowTest1SelectTargetSystem(Vector3 Org, Vector3 Vec)
    {
        bool functionOptionHasFocus = false;

        if (Active_Function_Option_Menu)
        {
            functionOptionHasFocus = ShouldKeepFunctionOptionAlive(Org, Vec);
        }

        bool virtualClutchHasFocus =
            IsLookingAtAnyActiveEyeShadowVirtualClutch(Org, Vec);

        if (!functionOptionHasFocus && !virtualClutchHasFocus)
        {
            DwellTest1SelectTargetSystem(Org, Vec, EyeShadowSelectTimeLength);
        }
        else
        {
            SelectedObj = null;
            DwellTargetActivated = false;
            DWELL_START_TIME = System.DateTime.Now;
        }

        UpdateEyeShadowVirtualClutchList(Org, Vec);
    }

    private bool IsLookingAtAnyActiveEyeShadowVirtualClutch(Vector3 Org, Vector3 Vec)
    {
        if (ActiveEyeShadowVirtualClutchList == null)
            return false;

        for (int i = 0; i < ActiveEyeShadowVirtualClutchList.Count; i++)
        {
            EyeShadowVirtualClutchState state = ActiveEyeShadowVirtualClutchList[i];

            if (state == null || state.virtualObject == null)
                continue;

            if (IsLookingAtObject(state.virtualObject, Org, Vec))
                return true;
        }

        return false;
    }

    private void ActivateTest1EyeShadowVirtualClutch(Vector3 Org, Vector3 Vec, GameObject originalObject)
    {
        if (originalObject == null)
            return;

        int index = BaseItems.IndexOf(originalObject);

        if (index < 0)
            return;

        if (BaseItems_Virtual_Clutch == null || index >= BaseItems_Virtual_Clutch.Count)
            return;

        GameObject virtualObject = BaseItems_Virtual_Clutch[index];

        if (virtualObject == null)
            return;

        EyeShadowVirtualClutchState existingState =
            GetEyeShadowVirtualClutchStateByIndex(index);

        if (existingState != null)
        {
            existingState.keepTime = System.DateTime.Now;
            existingState.selectStartTime = System.DateTime.Now;

            SetObjectAlpha(existingState.virtualObject, 1f);
            existingState.virtualObject.SetActive(true);
            ResetEyeShadowVirtualClutchLine(existingState.originalObject, existingState.virtualObject);

            SelectedObj = originalObject.transform;
            DwellTargetActivated = true;
            DWELL_START_TIME = System.DateTime.Now;

            return;
        }

        Vector3 originalCenter = GetObjectCenter(originalObject);

        Vector3 virtualPos = GetEyeShadowVirtualClutchPosition(
            Org,
            Vec,
            originalCenter,
            BaseItems_Background_Pos,
            BaseItemsDistance
        );

        virtualObject.transform.position = virtualPos;
        SetObjectAlpha(virtualObject, 1f);
        virtualObject.SetActive(true);

        ResetEyeShadowVirtualClutchLine(originalObject, virtualObject);

        EyeShadowVirtualClutchState state = new EyeShadowVirtualClutchState();
        state.index = index;
        state.originalObject = originalObject;
        state.virtualObject = virtualObject;
        state.selectStartTime = System.DateTime.Now;
        state.keepTime = System.DateTime.Now;

        ActiveEyeShadowVirtualClutchList.Add(state);

        SelectedObj = originalObject.transform;
        DwellTargetActivated = true;
        DWELL_START_TIME = System.DateTime.Now;
    }

    private void UpdateEyeShadowVirtualClutchList(Vector3 Org, Vector3 Vec)
    {
        if (ActiveEyeShadowVirtualClutchList == null)
            return;

        for (int i = ActiveEyeShadowVirtualClutchList.Count - 1; i >= 0; i--)
        {
            EyeShadowVirtualClutchState state = ActiveEyeShadowVirtualClutchList[i];

            if (state == null ||
                state.originalObject == null ||
                state.virtualObject == null ||
                !state.virtualObject.activeSelf)
            {
                ActiveEyeShadowVirtualClutchList.RemoveAt(i);
                continue;
            }

            bool lookingAtVirtualObject = IsLookingAtObject(state.virtualObject, Org, Vec);
            bool lookingAtOriginalObject = IsLookingAtObject(state.originalObject, Org, Vec);

            bool currentMenuKeepsThisVC = false;

            if (Active_Function_Option_Menu &&
                Function_Option_Source_Object == state.virtualObject &&
                ShouldKeepFunctionOptionAlive(Org, Vec))
            {
                currentMenuKeepsThisVC = true;
            }

            bool currentMenuBelongsToThisVC =
                Active_Function_Option_Menu &&
                Function_Option_Source_Object == state.virtualObject;

            if (currentMenuBelongsToThisVC)
            {
                if (currentMenuKeepsThisVC || lookingAtVirtualObject || lookingAtOriginalObject)
                {
                    state.keepTime = System.DateTime.Now;
                    state.selectStartTime = System.DateTime.Now;
                    SetObjectAlpha(state.virtualObject, 1f);
                }
                else
                {
                    state.selectStartTime = System.DateTime.Now;

                    double liveTime = GET_SUB_SECONDS(state.keepTime, System.DateTime.Now);
                    float percent = 1f - (float)(liveTime / EyeShadowVirtualClutchLiveTime);

                    if (percent <= 0f)
                    {
                        if (Test2Begin && state.originalObject != null)
                        {
                            int itemIndex = GetTest2ItemIndex(state.originalObject);

                            if (itemIndex >= 0)
                            {
                                RecordTest2ProcessEvent(
                                    "VirtualClutchTimeout",
                                    "",
                                    itemIndex,
                                    GetTest2PlatformIndexByPlacedItem(itemIndex),
                                    "EyeShadow virtual clutch timeout."
                                );
                            }
                        }

                        HideEyeShadowVirtualClutchObject_Immediate(state.virtualObject);
                        ActiveEyeShadowVirtualClutchList.RemoveAt(i);
                    }
                    else
                    {
                        SetObjectAlpha(state.virtualObject, percent);
                    }
                }
            }
            else if (lookingAtVirtualObject)
            {
                state.keepTime = System.DateTime.Now;
                SetObjectAlpha(state.virtualObject, 1f);

                SetDwellRingTime(EyeShadowVirtualSelectTimeLength);

                Vector3 dwellAnchor;

                if (Test2Build)
                {
                    dwellAnchor =
                        GetTest2InteractionAnchor(
                            state.originalObject,
                            Org,
                            Vec
                        );
                }
                else
                {
                    dwellAnchor = GetDwellCenterAnchorPosition(Org, Vec);
                }

                if (dwellRing != null)
                {
                    dwellRing.UpdateDwell(dwellAnchor);
                }

                if (GET_SUB_SECONDS(state.selectStartTime, System.DateTime.Now) >= EyeShadowVirtualSelectTimeLength)
                {
                    OpenEyeShadowFunctionOptionMenu(Org, Vec, state);
                    state.selectStartTime = System.DateTime.Now;
                }
            }
            else if (lookingAtOriginalObject || currentMenuKeepsThisVC)
            {
                state.keepTime = System.DateTime.Now;
                state.selectStartTime = System.DateTime.Now;
                SetObjectAlpha(state.virtualObject, 1f);
            }
            else
            {
                state.selectStartTime = System.DateTime.Now;

                double liveTime = GET_SUB_SECONDS(state.keepTime, System.DateTime.Now);
                float percent = 1f - (float)(liveTime / EyeShadowVirtualClutchLiveTime);

                if (percent <= 0f)
                {
                    if (Test2Begin && state.originalObject != null)
                    {
                        int itemIndex = GetTest2ItemIndex(state.originalObject);

                        if (itemIndex >= 0)
                        {
                            RecordTest2ProcessEvent(
                                "VirtualClutchTimeout",
                                "",
                                itemIndex,
                                GetTest2PlatformIndexByPlacedItem(itemIndex),
                                "EyeShadow virtual clutch timeout."
                            );
                        }
                    }

                    HideEyeShadowVirtualClutchObject_Immediate(state.virtualObject);
                    ActiveEyeShadowVirtualClutchList.RemoveAt(i);
                }
                else
                {
                    SetObjectAlpha(state.virtualObject, percent);
                }
            }
        }
    }

    private void OpenEyeShadowFunctionOptionMenu(
    Vector3 Org,
    Vector3 Vec,
    EyeShadowVirtualClutchState state)
    {
        if (state == null)
            return;

        if (state.originalObject == null || state.virtualObject == null)
            return;

        string[] optionNames = null;

        if (Test1Build)
        {
            optionNames = Test1OptionNames;
        }
        else if (Test2Build)
        {
            int itemIndex = GetTest2ItemIndex(state.originalObject);

            if (itemIndex < 0)
                return;

            optionNames = GetTest2OptionNamesForItem(itemIndex);
        }

        if (optionNames == null || optionNames.Length == 0)
            return;

        if (dwellRing != null)
        {
            dwellRing.ConsumeCompleteSignal();
            dwellRing.DeactivateDwell();
        }

        Vector3 menuCenter = GetObjectCenter(state.virtualObject);

        Display_Function_Option_Menu(
            Org,
            Vec,
            menuCenter,
            state.virtualObject,
            state.originalObject,
            optionNames,
            Function_Option_Live_Time,
            EyeShadowVirtualSelectTimeLength,
            false,
            true
        );

        state.keepTime = System.DateTime.Now;
        state.selectStartTime = System.DateTime.Now;
    }

    private EyeShadowVirtualClutchState GetEyeShadowVirtualClutchStateByIndex(int index)
    {
        if (ActiveEyeShadowVirtualClutchList == null)
            return null;

        for (int i = 0; i < ActiveEyeShadowVirtualClutchList.Count; i++)
        {
            if (ActiveEyeShadowVirtualClutchList[i] != null &&
                ActiveEyeShadowVirtualClutchList[i].index == index)
            {
                return ActiveEyeShadowVirtualClutchList[i];
            }
        }

        return null;
    }

    private EyeShadowVirtualClutchState GetEyeShadowVirtualClutchStateByVirtualObject(GameObject virtualObject)
    {
        if (virtualObject == null)
            return null;

        if (ActiveEyeShadowVirtualClutchList == null)
            return null;

        for (int i = 0; i < ActiveEyeShadowVirtualClutchList.Count; i++)
        {
            if (ActiveEyeShadowVirtualClutchList[i] != null &&
                ActiveEyeShadowVirtualClutchList[i].virtualObject == virtualObject)
            {
                return ActiveEyeShadowVirtualClutchList[i];
            }
        }

        return null;
    }

    private void RemoveEyeShadowVirtualClutchStateByVirtualObject(GameObject virtualObject, bool hideImmediate)
    {
        if (virtualObject == null)
            return;

        if (ActiveEyeShadowVirtualClutchList == null)
            return;

        for (int i = ActiveEyeShadowVirtualClutchList.Count - 1; i >= 0; i--)
        {
            EyeShadowVirtualClutchState state = ActiveEyeShadowVirtualClutchList[i];

            if (state != null && state.virtualObject == virtualObject)
            {
                if (hideImmediate)
                {
                    HideEyeShadowVirtualClutchObject_Immediate(state.virtualObject);
                }

                ActiveEyeShadowVirtualClutchList.RemoveAt(i);
                return;
            }
        }

        if (hideImmediate)
        {
            HideEyeShadowVirtualClutchObject_Immediate(virtualObject);
        }
    }

    private Vector3 GetEyeShadowVirtualClutchPosition(
        Vector3 Org,
        Vector3 Vec,
        Vector3 originalCenter,
        Vector3 sceneCenter,
        float defaultDistance)
    {
        Vector3 dirToOriginal = originalCenter - Org;

        if (dirToOriginal.sqrMagnitude < 0.0001f)
        {
            dirToOriginal = Vec;
        }

        if (dirToOriginal.sqrMagnitude < 0.0001f && Camera.main != null)
        {
            dirToOriginal = Camera.main.transform.forward;
        }

        if (dirToOriginal.sqrMagnitude < 0.0001f)
        {
            dirToOriginal = Vector3.forward;
        }

        dirToOriginal.Normalize();

        float distance = Vector3.Distance(Org, originalCenter);

        if (distance < 0.01f)
        {
            distance = defaultDistance;
        }

        Vector3 outwardDir = GetOutwardDirectionFromSceneCenter(
            originalCenter,
            sceneCenter,
            dirToOriginal
        );

        float offsetDistance = Mathf.Tan(EyeShadowVirtualOffsetAngle * Mathf.Deg2Rad) * distance;

        return originalCenter + outwardDir * offsetDistance;
    }

    private Vector3 GetTest2PlacedItemEyeShadowVirtualClutchPosition(
    Vector3 Org,
    Vector3 Vec,
    GameObject originalObject)
    {
        if (originalObject == null)
        {
            return GetGazeAnchorAtDistance(
                Org,
                Vec,
                DwellRingDistance
            );
        }

        Vector3 originalCenter = GetObjectCenter(originalObject);

        float distance = Vector3.Distance(
            Org,
            originalCenter
        );

        if (distance < 0.01f)
        {
            distance = Test2PlacedItemDisplayDistance;
        }

        float offsetDistance =
            Mathf.Tan(Test2PlacedEyeShadowVCOffsetAngle * Mathf.Deg2Rad) * distance;

        offsetDistance =
            Mathf.Max(
                offsetDistance,
                Test2PlacedEyeShadowVC_MinOffset
            );

        // 放到台子上的物体，VC 固定出现在物体正上方。
        // 这里使用 world up，避免因为头部/视线方向变化导致 VC 乱跑。
        return originalCenter + Vector3.up * offsetDistance;
    }

    private Vector3 GetOutwardDirectionFromSceneCenter(
        Vector3 objectCenter,
        Vector3 sceneCenter,
        Vector3 viewDirection)
    {
        Vector3 centerToObject = objectCenter - sceneCenter;
        Vector3 outwardOnPlane = Vector3.ProjectOnPlane(centerToObject, viewDirection);

        if (outwardOnPlane.sqrMagnitude > 0.0001f)
        {
            return outwardOnPlane.normalized;
        }

        Vector3 defaultBase = Vector3.down;

        if (Camera.main != null)
        {
            defaultBase = -Camera.main.transform.up;
        }

        Vector3 defaultDir = Vector3.ProjectOnPlane(defaultBase, viewDirection);

        if (defaultDir.sqrMagnitude > 0.0001f)
        {
            return defaultDir.normalized;
        }

        return Vector3.down;
    }

    private void ResetEyeShadowVirtualClutchLine(GameObject originalObject, GameObject virtualObject)
    {
        if (originalObject == null || virtualObject == null)
            return;

        LineRenderer line = virtualObject.GetComponent<LineRenderer>();

        if (line == null)
        {
            line = virtualObject.AddComponent<LineRenderer>();
        }

        line.positionCount = 2;
        line.useWorldSpace = true;

        line.SetPosition(0, GetObjectCenter(originalObject));
        line.SetPosition(1, GetObjectCenter(virtualObject));

        line.startWidth = 0.005f;
        line.endWidth = 0.005f;

        SetLineRendererMaterial(line);
    }

    private void ClearEyeShadowState()
    {
        if (ActiveEyeShadowVirtualClutchList != null)
        {
            for (int i = 0; i < ActiveEyeShadowVirtualClutchList.Count; i++)
            {
                EyeShadowVirtualClutchState state = ActiveEyeShadowVirtualClutchList[i];

                if (state != null && state.virtualObject != null)
                {
                    HideEyeShadowVirtualClutchObject_Immediate(state.virtualObject);
                }
            }

            ActiveEyeShadowVirtualClutchList.Clear();
        }

        if (EyeShadowVirtualClutch_Disappear_Object != null)
        {
            HideEyeShadowVirtualClutchObject_Immediate(EyeShadowVirtualClutch_Disappear_Object);
            EyeShadowVirtualClutch_Disappear_Object = null;
        }

        EyeShadowVirtualClutch_Disappearing = false;
    }

    private GameObject GetPairedVirtualClutchObject(GameObject targetObject)
    {
        if (targetObject == null)
            return null;

        if (Test1Build && BaseItems != null && BaseItems_Virtual_Clutch != null)
        {
            int index = BaseItems.IndexOf(targetObject);

            if (index >= 0 && index < BaseItems_Virtual_Clutch.Count)
            {
                return BaseItems_Virtual_Clutch[index];
            }
        }

        if (Test2Build && Test2Items != null && Test2Items_Virtual_Clutch != null)
        {
            int index = Test2Items.IndexOf(targetObject);

            if (index >= 0 && index < Test2Items_Virtual_Clutch.Count)
            {
                return Test2Items_Virtual_Clutch[index];
            }
        }

        return null;
    }

    private void SetVirtualClutchMaterial(GameObject virtualObject, int materialIndex)
    {
        if (virtualObject == null)
            return;

        if (Color_List == null)
            return;

        if (materialIndex < 0 || materialIndex >= Color_List.Length)
            return;

        if (Color_List[materialIndex] == null)
            return;

        Renderer renderer = virtualObject.GetComponent<Renderer>();

        if (renderer == null)
            return;

        Material material = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse"));
        material.color = Color_List[materialIndex].color;

        renderer.material = material;
    }

    private void SetObjectMaterialColor(GameObject targetObject, Color color)
    {
        if (targetObject == null)
            return;

        Renderer renderer = targetObject.GetComponent<Renderer>();

        if (renderer == null)
            return;

        renderer.material.color = color;
    }

    private void SetVirtualClutchColor(GameObject virtualObject, Color color)
    {
        if (virtualObject == null)
            return;

        Renderer renderer = virtualObject.GetComponent<Renderer>();

        if (renderer == null)
            return;

        Color newColor = color;
        newColor.a = renderer.material.color.a;

        renderer.material.color = newColor;
    }

    private void SyncPairedVirtualClutchMaterial(GameObject targetObject, int materialIndex)
    {
        GameObject virtualObject = GetPairedVirtualClutchObject(targetObject);

        if (virtualObject == null)
            return;

        SetVirtualClutchMaterial(virtualObject, materialIndex);
    }

    private void SetPairedVirtualClutchColor(GameObject targetObject, Color color)
    {
        GameObject virtualObject = GetPairedVirtualClutchObject(targetObject);

        if (virtualObject == null)
            return;

        SetVirtualClutchColor(virtualObject, color);
    }

    /***********************************************************************************************************/
    /*****************************************Function Option Button Functions**********************************/
    /***********************************************************************************************************/
    private string[] Test1OptionNames = { "S", "C", "H" };
    private string[] Test2OptionNames = { "+", "-", "P", "C" };
    private string[] Current_Function_Option_Names = null;

    private bool Active_Function_Option_Menu = false;

    private List<GameObject> Function_Option_Button_List = null;
    private List<GameObject> Function_Option_Text_List = null;
    private List<LineRenderer> Function_Option_Line_List = null;

    private System.DateTime Function_Option_Keep_Time;
    private System.DateTime Function_Option_Gaze_Time;

    private int Function_Option_Line_Material_Index = 4;
    private int Function_Option_Button_Material_Start_Index = 5;

    private float Function_Option_Button_Size = 2f;
    private float Function_Option_Button_Thickness = 0.01f;
    private float Function_Option_Text_Forward_Offset = 0.1f;

    private float Function_Option_Display_Angle = 10f;

    private double Function_Option_Live_Time = 1.5f;
    private float Current_Function_Option_Select_Time = 0.2f;

    private int Current_Function_Option_Focus = -1;

    private GameObject Function_Option_Source_Object = null;
    private GameObject Function_Option_Target_Object = null;

    private bool Function_Option_Block_Target_Selection = true;
    private bool Function_Option_Hide_Source_After_Selection = false;

    private Vector3 LastDwellActivationPosition;
    private Color IsFocusColor = Color.white;
    private Color DwellFocusColor = Color.red;
    private int HoldColorIndex = 1;

    private void Display_Function_Option_Menu(
        Vector3 Org,
        Vector3 Vec,
        Vector3 CenterPosition,
        GameObject SourceObject,
        GameObject ActionTargetObject,
        string[] optionNames,
        double liveTime,
        float selectTime,
        bool blockTargetSelection,
        bool hideSourceAfterSelection)
    {
        Clear_Function_Option_Menu_Immediate();

        if (optionNames == null || optionNames.Length == 0)
            return;

        if (Function_Option_Button_List == null)
        {
            Function_Option_Button_List = new List<GameObject>();
        }

        if (Function_Option_Text_List == null)
        {
            Function_Option_Text_List = new List<GameObject>();
        }

        if (Function_Option_Line_List == null)
        {
            Function_Option_Line_List = new List<LineRenderer>();
        }

        Active_Function_Option_Menu = true;
        Current_Function_Option_Names = optionNames;
        Current_Function_Option_Focus = -1;

        Function_Option_Keep_Time = System.DateTime.Now;
        Function_Option_Gaze_Time = System.DateTime.Now;
        Function_Option_Live_Time = liveTime;
        Current_Function_Option_Select_Time = selectTime;

        Function_Option_Source_Object = SourceObject;
        Function_Option_Target_Object = ActionTargetObject;

        Function_Option_Block_Target_Selection = blockTargetSelection;
        Function_Option_Hide_Source_After_Selection = hideSourceAfterSelection;

        Vector3 dirToCenter = CenterPosition - Org;

        if (dirToCenter.sqrMagnitude < 0.0001f)
        {
            dirToCenter = Vec;
        }

        if (dirToCenter.sqrMagnitude < 0.0001f && Camera.main != null)
        {
            dirToCenter = Camera.main.transform.forward;
        }

        if (dirToCenter.sqrMagnitude < 0.0001f)
        {
            dirToCenter = Vector3.forward;
        }

        dirToCenter.Normalize();

        float centerDistance = Vector3.Distance(Org, CenterPosition);

        if (centerDistance < 0.01f)
        {
            centerDistance = 4.5f;
            CenterPosition = Org + dirToCenter * centerDistance;
        }
        float offsetDistance = Mathf.Tan(Function_Option_Display_Angle * Mathf.Deg2Rad) * centerDistance;

        Vector3 rightBase = Vector3.right;
        Vector3 upBase = Vector3.up;

        if (Camera.main != null)
        {
            rightBase = Camera.main.transform.right;
            upBase = Camera.main.transform.up;
        }

        Vector3 rightOnPlane = Vector3.ProjectOnPlane(rightBase, dirToCenter).normalized;
        Vector3 upOnPlane = Vector3.ProjectOnPlane(upBase, dirToCenter).normalized;

        if (rightOnPlane.sqrMagnitude < 0.0001f)
        {
            rightOnPlane = Vector3.ProjectOnPlane(Vector3.right, dirToCenter).normalized;
        }

        if (upOnPlane.sqrMagnitude < 0.0001f)
        {
            upOnPlane = Vector3.ProjectOnPlane(Vector3.up, dirToCenter).normalized;
        }

        if (rightOnPlane.sqrMagnitude < 0.0001f)
        {
            rightOnPlane = Vector3.right;
        }

        if (upOnPlane.sqrMagnitude < 0.0001f)
        {
            upOnPlane = Vector3.up;
        }

        if (Test2Build)
        {
            Vector3 referenceUp = Vector3.up;

            if (Camera.main != null)
            {
                referenceUp = Camera.main.transform.up;
            }

            Vector3 test2Right = Vector3.Cross(referenceUp, dirToCenter);

            if (test2Right.sqrMagnitude < 0.0001f)
            {
                test2Right = Vector3.Cross(Vector3.right, dirToCenter);
            }

            if (test2Right.sqrMagnitude < 0.0001f)
            {
                test2Right = Vector3.right;
            }

            test2Right.Normalize();

            Vector3 test2Up = Vector3.Cross(dirToCenter, test2Right);

            if (test2Up.sqrMagnitude < 0.0001f)
            {
                test2Up = Vector3.up;
            }

            test2Up.Normalize();

            rightOnPlane = test2Right;
            upOnPlane = test2Up;
        }

        for (int i = 0; i < optionNames.Length; i++)
        {
            Vector3 offsetDir = Vector3.zero;

            if (optionNames.Length == 1)
            {
                offsetDir = upOnPlane;
            }
            else if (optionNames.Length == 2)
            {
                if (i == 0)
                {
                    offsetDir = -rightOnPlane;
                }
                else
                {
                    offsetDir = rightOnPlane;
                }
            }
            else if (optionNames.Length == 3)
            {
                // Test1: 上、左下、右下
                if (i == 0)
                {
                    offsetDir = upOnPlane;
                }
                else if (i == 1)
                {
                    offsetDir = (-0.5f * upOnPlane - 0.866f * rightOnPlane).normalized;
                }
                else
                {
                    offsetDir = (-0.5f * upOnPlane + 0.866f * rightOnPlane).normalized;
                }
            }
            else if (optionNames.Length == 4)
            {
                // Test2: 左上、右上、左下、右下
                if (i == 0)
                {
                    offsetDir = (-rightOnPlane + upOnPlane).normalized;
                }
                else if (i == 1)
                {
                    offsetDir = (rightOnPlane + upOnPlane).normalized;
                }
                else if (i == 2)
                {
                    offsetDir = (-rightOnPlane - upOnPlane).normalized;
                }
                else
                {
                    offsetDir = (rightOnPlane - upOnPlane).normalized;
                }
            }
            else
            {
                float center = (optionNames.Length - 1) / 2f;
                offsetDir = rightOnPlane * (i - center);
            }

            Vector3 buttonPos = CenterPosition + offsetDir * offsetDistance;
            Vector3 textPos = buttonPos - dirToCenter * Function_Option_Text_Forward_Offset;

            GameObject button = Create_Function_Option_Button(
                Org,
                buttonPos,
                i,
                "Function_Option_" + optionNames[i]
            );

            GameObject text = Create_Function_Option_Text(
                Org,
                textPos,
                optionNames[i],
                "Function_Option_Text_" + optionNames[i]
            );

            Function_Option_Button_List.Add(button);
            Function_Option_Text_List.Add(text);

            LineRenderer line = Create_Function_Option_Line(SourceObject, button);
            Function_Option_Line_List.Add(line);
        }

        if (Test1Begin)
        {
            Test1FunctionMenuOpenCount++;
        }

        if (Test2Begin)
        {
            int itemIndex = GetTest2ItemIndex(ActionTargetObject);
            int platformIndex = GetTest2PlatformIndex(ActionTargetObject);

            RecordTest2ProcessEvent(
                "FunctionMenuOpen",
                "",
                itemIndex,
                platformIndex,
                "Options=" + string.Join("|", optionNames)
            );
        }
    }

    private GameObject Create_Function_Option_Button(Vector3 Org, Vector3 pos, int index, string name)
    {
        GameObject temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
        temp.name = name;
        temp.transform.position = pos;

        float dis = Vector3.Distance(Org, pos);

        if (dis < 0.01f)
        {
            dis = Function_Option_Button_Size;
        }

        float buttonScaleXY = Mathf.Tan(Function_Option_Button_Size / 2f * Mathf.Deg2Rad) * dis * 2f;
        float buttonScaleZ = Function_Option_Button_Thickness;

        temp.transform.localScale = new Vector3(buttonScaleXY, buttonScaleXY, buttonScaleZ);

        temp.AddComponent<EyeTrackingArea>();
        temp.AddComponent<Angle_Distance>();

        int colorIndex = Function_Option_Button_Material_Start_Index + index;

        if (Color_List != null &&
            colorIndex >= 0 &&
            colorIndex < Color_List.Length &&
            Color_List[colorIndex] != null)
        {
            temp.GetComponent<Renderer>().material = Color_List[colorIndex];
        }

        Vector3 dir = Org - temp.transform.position;

        if (dir.sqrMagnitude > 0.0001f)
        {
            temp.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up);
        }

        return temp;
    }

    private GameObject Create_Function_Option_Text(Vector3 Org, Vector3 pos, string text, string name)
    {
        GameObject temp = new GameObject(name);
        temp.transform.position = pos;

        TextMeshPro tmp = temp.AddComponent<TextMeshPro>();
        tmp.text = text;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.fontSize = 30f;
        tmp.enableWordWrapping = false;
        tmp.color = Color.white;

        float dis = Vector3.Distance(Org, pos);

        if (dis < 0.01f)
        {
            dis = Function_Option_Button_Size;
        }

        float textScale = Mathf.Tan(Function_Option_Button_Size / 2f * Mathf.Deg2Rad) * dis * 2f;

        // 原来是 0.12f，太小；这里放大一点
        temp.transform.localScale = Vector3.one * textScale * 0.22f;

        Vector3 dir = Org - temp.transform.position;

        if (dir.sqrMagnitude > 0.0001f)
        {
            // 原来的 Quaternion.LookRotation(dir.normalized, Vector3.up) 在你的场景里是反的
            temp.transform.rotation =
                Quaternion.LookRotation(dir.normalized, Vector3.up) *
                Quaternion.Euler(0f, 180f, 0f);
        }

        return temp;
    }

    private LineRenderer Create_Function_Option_Line(GameObject sourceObject, GameObject optionButton)
    {
        if (sourceObject == null || optionButton == null)
            return null;

        GameObject lineObject = new GameObject("Function_Option_Line_" + optionButton.name);
        LineRenderer line = lineObject.AddComponent<LineRenderer>();

        line.useWorldSpace = true;
        line.positionCount = 2;

        line.SetPosition(0, GetObjectCenter(sourceObject));
        line.SetPosition(1, optionButton.transform.position);

        line.startWidth = 0.005f;
        line.endWidth = 0.005f;

        SetLineRendererMaterial(line);

        return line;
    }

    private void Update_Function_Option_Menu(Vector3 Org, Vector3 Vec)
    {
        if (!Active_Function_Option_Menu)
            return;

        if (Function_Option_Button_List == null || Function_Option_Button_List.Count == 0)
        {
            Clear_Function_Option_Menu_Immediate();
            return;
        }

        if (!UpdateFunctionOptionLifetime(Org, Vec))
        {
            return;
        }

        int resultIndex = -1;
        float bestAngle = float.MaxValue;

        for (int i = 0; i < Function_Option_Button_List.Count; i++)
        {
            if (Function_Option_Button_List[i] == null)
                continue;

            Angle_Distance angleDistance = Function_Option_Button_List[i].GetComponent<Angle_Distance>();

            if (angleDistance == null)
                continue;

            float data = angleDistance.Return_Dis_and_Ang(Org, Vec);

            if (data <= Gaze_Min_Angle && data < bestAngle)
            {
                bestAngle = data;
                resultIndex = i;
            }
        }

        if (resultIndex == -1)
        {
            Current_Function_Option_Focus = -1;
            Function_Option_Gaze_Time = System.DateTime.Now;

            if (dwellRing != null)
            {
                dwellRing.DeactivateDwell();
            }

            return;
        }

        SetDwellRingTime(Current_Function_Option_Select_Time);

        Vector3 dwellAnchor;

        if (Test2Build)
        {
            dwellAnchor =
                GetTest2ButtonDwellAnchor(
                    Function_Option_Button_List[resultIndex],
                    Org,
                    Vec
                );
        }
        else
        {
            dwellAnchor = GetDwellCenterAnchorPosition(Org, Vec);
        }

        if (dwellRing != null)
        {
            dwellRing.UpdateDwell(dwellAnchor);
        }

        if (Current_Function_Option_Focus != resultIndex)
        {
            Current_Function_Option_Focus = resultIndex;
            Function_Option_Gaze_Time = System.DateTime.Now;
            return;
        }

        if (GET_SUB_SECONDS(Function_Option_Gaze_Time, System.DateTime.Now) >= Current_Function_Option_Select_Time)
        {
            bool blockTargetSelection = Function_Option_Block_Target_Selection;
            bool hideSourceAfterSelection = Function_Option_Hide_Source_After_Selection;
            GameObject sourceObject = Function_Option_Source_Object;

            if (dwellRing != null)
            {
                dwellRing.ConsumeCompleteSignal();
                dwellRing.DeactivateDwell();
            }

            On_Function_Option_Selected(resultIndex);

            Clear_Function_Option_Menu_Immediate();

            if (hideSourceAfterSelection)
            {
                RemoveEyeShadowVirtualClutchStateByVirtualObject(sourceObject, true);
            }

            if (blockTargetSelection)
            {
                ClearDwellTargetState(false);
            }
        }
    }

    private void On_Function_Option_Selected(int optionIndex)
    {
        string optionName = "";

        if (Current_Function_Option_Names != null &&
            optionIndex >= 0 &&
            optionIndex < Current_Function_Option_Names.Length)
        {
            optionName = Current_Function_Option_Names[optionIndex];
        }

        ExecuteFunctionOption(optionName, Function_Option_Target_Object);

        Debug.Log("[GazeRI][FunctionOption] Selected: " + optionName);
    }

    private void Clear_Function_Option_Menu()
    {
        StartFunctionOptionDisappear();
    }

    private Vector3 GetObjectCenter(GameObject obj)
    {
        if (obj == null)
            return Vector3.zero;

        Renderer renderer = obj.GetComponent<Renderer>();

        if (renderer != null)
        {
            return renderer.bounds.center;
        }

        return obj.transform.position;
    }

    private void SetLineRendererMaterial(LineRenderer line)
    {
        if (line == null)
            return;

        if (Color_List == null)
            return;

        if (Function_Option_Line_Material_Index < 0 ||
            Function_Option_Line_Material_Index >= Color_List.Length)
            return;

        if (Color_List[Function_Option_Line_Material_Index] == null)
            return;

        line.material = Color_List[Function_Option_Line_Material_Index];
    }

    private bool ShouldKeepFunctionOptionAlive(Vector3 Org, Vector3 Vec)
    {
        if (IsLookingAtObject(Function_Option_Source_Object, Org, Vec))
            return true;

        if (IsLookingAtObject(Function_Option_Target_Object, Org, Vec))
            return true;

        if (Function_Option_Button_List != null)
        {
            for (int i = 0; i < Function_Option_Button_List.Count; i++)
            {
                if (IsLookingAtObject(Function_Option_Button_List[i], Org, Vec))
                    return true;
            }
        }

        return false;
    }

    private bool UpdateFunctionOptionLifetime(Vector3 Org, Vector3 Vec)
    {
        if (!Active_Function_Option_Menu)
            return false;

        bool keepAlive = ShouldKeepFunctionOptionAlive(Org, Vec);

        if (keepAlive)
        {
            Function_Option_Keep_Time = System.DateTime.Now;

            SetFunctionOptionButtonsAlpha(1f);

            return true;
        }

        float percent = 1f - (float)(GET_SUB_SECONDS(Function_Option_Keep_Time, System.DateTime.Now) / Function_Option_Live_Time);

        if (percent <= 0f)
        {
            if (Test1Begin)
            {
                Test1FunctionMenuTimeoutCount++;
            }

            GameObject sourceObject = Function_Option_Source_Object;
            bool hideSourceAfterSelection = Function_Option_Hide_Source_After_Selection;
            bool blockTargetSelection = Function_Option_Block_Target_Selection;

            if (Test2Begin)
            {
                int itemIndex = GetTest2ItemIndex(Function_Option_Target_Object);
                int platformIndex = GetTest2PlatformIndex(Function_Option_Target_Object);

                RecordTest2ProcessEvent(
                    "FunctionMenuTimeout",
                    "",
                    itemIndex,
                    platformIndex,
                    "Function option menu timeout."
                );
            }

            Clear_Function_Option_Menu_Immediate();

            if (hideSourceAfterSelection)
            {
                EyeShadowVirtualClutchState state =
                    GetEyeShadowVirtualClutchStateByVirtualObject(sourceObject);

                if (state != null)
                {
                    state.selectStartTime = System.DateTime.Now;
                }
            }

            if (blockTargetSelection)
            {
                ClearDwellTargetState(false);
            }

            return false;
        }

        SetFunctionOptionButtonsAlpha(percent);

        return true;
    }

    private void SetFunctionOptionButtonsAlpha(float alpha)
    {
        if (Function_Option_Button_List == null)
            return;

        for (int i = 0; i < Function_Option_Button_List.Count; i++)
        {
            if (Function_Option_Button_List[i] != null)
            {
                SetObjectAlpha(Function_Option_Button_List[i], alpha);
            }
        }
    }

    private bool IsLookingAtObject(GameObject obj, Vector3 Org, Vector3 Vec)
    {
        if (obj == null)
            return false;

        if (!obj.activeSelf)
            return false;

        Angle_Distance angleDistance = obj.GetComponent<Angle_Distance>();

        if (angleDistance == null)
            return false;

        float data = angleDistance.Return_Dis_and_Ang(Org, Vec);

        return data <= Gaze_Min_Angle;
    }

    /***********************************************************************************************************/
    /*****************************************Disappear Control Functions***************************************/
    /***********************************************************************************************************/
    private bool EyeShadowVirtualClutch_Disappearing = false;
    private GameObject EyeShadowVirtualClutch_Disappear_Object = null;
    private System.DateTime EyeShadowVirtualClutch_Disappear_Begin;
    private float EyeShadowVirtualClutch_Disappear_Duration = 1f;

    private void StartFunctionOptionDisappear()
    {
        // 文字和线不渐隐，直接清理
        ClearFunctionOptionTextAndLineImmediate();
    }

    private void Clear_Function_Option_Menu_Immediate()
    {
        if (Function_Option_Button_List != null)
        {
            for (int i = 0; i < Function_Option_Button_List.Count; i++)
            {
                if (Function_Option_Button_List[i] != null)
                {
                    SetObjectAlpha(Function_Option_Button_List[i], 1f);
                    Destroy(Function_Option_Button_List[i]);
                }
            }

            Function_Option_Button_List.Clear();
        }

        ClearFunctionOptionTextAndLineImmediate();

        Active_Function_Option_Menu = false;
        Current_Function_Option_Names = null;
        Current_Function_Option_Focus = -1;

        Function_Option_Source_Object = null;
        Function_Option_Target_Object = null;

        Function_Option_Block_Target_Selection = true;
        Function_Option_Hide_Source_After_Selection = false;

        Function_Option_Gaze_Time = System.DateTime.Now;
    }

    private void ClearFunctionOptionTextAndLineImmediate()
    {
        if (Function_Option_Text_List != null)
        {
            for (int i = 0; i < Function_Option_Text_List.Count; i++)
            {
                if (Function_Option_Text_List[i] != null)
                {
                    Destroy(Function_Option_Text_List[i]);
                }
            }

            Function_Option_Text_List.Clear();
        }

        if (Function_Option_Line_List != null)
        {
            for (int i = 0; i < Function_Option_Line_List.Count; i++)
            {
                if (Function_Option_Line_List[i] != null)
                {
                    Destroy(Function_Option_Line_List[i].gameObject);
                }
            }

            Function_Option_Line_List.Clear();
        }
    }

    private void StartEyeShadowVirtualClutchDisappear(GameObject virtualObject)
    {
        if (virtualObject == null)
            return;

        LineRenderer line = virtualObject.GetComponent<LineRenderer>();

        if (line != null)
        {
            line.positionCount = 0;
        }

        EyeShadowVirtualClutch_Disappearing = true;
        EyeShadowVirtualClutch_Disappear_Object = virtualObject;
        EyeShadowVirtualClutch_Disappear_Begin = System.DateTime.Now;
    }

    private void UpdateEyeShadowVirtualClutchDisappear()
    {
        if (!EyeShadowVirtualClutch_Disappearing)
            return;

        if (EyeShadowVirtualClutch_Disappear_Object == null)
        {
            EyeShadowVirtualClutch_Disappearing = false;
            return;
        }

        float percent = 1f - (float)(GET_SUB_SECONDS(EyeShadowVirtualClutch_Disappear_Begin, System.DateTime.Now) / EyeShadowVirtualClutch_Disappear_Duration);

        if (percent <= 0f)
        {
            SetObjectAlpha(EyeShadowVirtualClutch_Disappear_Object, 1f);
            EyeShadowVirtualClutch_Disappear_Object.SetActive(false);

            LineRenderer line = EyeShadowVirtualClutch_Disappear_Object.GetComponent<LineRenderer>();

            if (line != null)
            {
                line.positionCount = 0;
            }

            EyeShadowVirtualClutch_Disappear_Object = null;
            EyeShadowVirtualClutch_Disappearing = false;
            return;
        }

        SetObjectAlpha(EyeShadowVirtualClutch_Disappear_Object, percent);
    }

    private void SetObjectAlpha(GameObject obj, float alpha)
    {
        if (obj == null)
            return;

        Renderer renderer = obj.GetComponent<Renderer>();

        if (renderer == null)
            return;

        Material material = renderer.material;

        Color color = material.color;
        color.a = alpha;
        material.color = color;

        renderer.material = material;
    }

    private void HideEyeShadowVirtualClutchObject_Immediate(GameObject virtualObject)
    {
        if (virtualObject == null)
            return;

        SetObjectAlpha(virtualObject, 1f);
        virtualObject.SetActive(false);

        LineRenderer line = virtualObject.GetComponent<LineRenderer>();

        if (line != null)
        {
            line.positionCount = 0;
        }
    }

    /***********************************************************************************************************/
    /*****************************************Function Execution Functions**************************************/
    /***********************************************************************************************************/
    private void ExecuteFunctionOption(string optionName, GameObject targetObject)
    {
        if (string.IsNullOrEmpty(optionName))
            return;

        if (optionName == "H")
        {
            ExecuteHighlightTarget(targetObject);
        }
        else if (optionName == "S")
        {
            ExecuteSelectTarget(targetObject);
        }
        else if (optionName == "C")
        {
            if (Test1Build)
            {
                ExecuteConfirmSelectedTargets(targetObject);
            }
            else if (Test2Build)
            {
                ExecuteTest2PlaceFunction(targetObject);
            }
        }
        else if (optionName == "+")
        {
            ExecutePlusFunction(targetObject);
        }
        else if (optionName == "-")
        {
            ExecuteMinusFunction(targetObject);
        }
        else if (optionName == "P")
        {
            ExecutePFunction(targetObject);
        }

        CheckTest1Finished();
    }

    private void ExecuteHighlightTarget(GameObject targetObject)
    {
        int index = GetTest1TargetIndex(targetObject);

        if (index < 0)
            return;

        string stateBefore = GetTest1TargetStateName(index);

        bool isError = true;
        string errorType = "WrongH/错误H";

        if (BaseHighlightIndex != null && BaseHighlightIndex.Contains(index))
        {
            isError = false;
            errorType = "None/无";
        }

        RemoveIndexFromList(BaseHighlightIndex, index);
        RemoveIndexFromList(PendingHoldIndex, index);
        RemoveIndexFromList(ConfirmedIndex, index);

        AddIndexToList(BaseHoldIndex, index);

        SetTest1ObjectMaterial(index, HoldColorIndex);

        string stateAfter = GetTest1TargetStateName(index);

        RecordTest1OperationEvent(
            "H",
            index,
            stateBefore,
            stateAfter,
            isError,
            errorType
        );
    }

    private void ExecuteSelectTarget(GameObject targetObject)
    {
        int index = GetTest1TargetIndex(targetObject);

        if (index < 0)
            return;

        string stateBefore = GetTest1TargetStateName(index);

        bool isError = false;
        string errorType = "None/无";

        if (BaseHighlightIndex != null && BaseHighlightIndex.Contains(index))
        {
            isError = true;
            errorType = "HighlightBeforeS/Highlight目标未先H直接S";

            RecordTest1OperationEvent(
                "S",
                index,
                stateBefore,
                GetTest1TargetStateName(index),
                isError,
                errorType
            );

            return;
        }

        if (BaseHoldIndex == null || !BaseHoldIndex.Contains(index))
        {
            isError = true;
            errorType = "WrongS/错误S";
        }

        RemoveIndexFromList(BaseHoldIndex, index);
        RemoveIndexFromList(ConfirmedIndex, index);

        AddIndexToList(PendingHoldIndex, index);

        ExecuteTargetVisualFeedback(index, "S");

        string stateAfter = GetTest1TargetStateName(index);

        RecordTest1OperationEvent(
            "S",
            index,
            stateBefore,
            stateAfter,
            isError,
            errorType
        );
    }

    private void ExecuteConfirmSelectedTargets(GameObject currentTargetObject)
    {
        int currentIndex = GetTest1TargetIndex(currentTargetObject);

        string stateBefore = "Invalid/无效目标";

        if (currentIndex >= 0)
        {
            stateBefore = GetTest1TargetStateName(currentIndex);
        }

        bool isError = false;
        string errorType = "None/无";
        bool shouldConfirmCurrentTarget = false;

        if (currentIndex < 0)
        {
            isError = true;
            errorType = "InvalidC/无效C";
        }
        else if (BaseHighlightIndex != null && BaseHighlightIndex.Contains(currentIndex))
        {
            isError = true;
            errorType = "HighlightBeforeC/Highlight目标未先H直接C";
        }
        else if ((BaseHoldIndex != null && BaseHoldIndex.Contains(currentIndex)) ||
                 (PendingHoldIndex != null && PendingHoldIndex.Contains(currentIndex)))
        {
            shouldConfirmCurrentTarget = true;
        }
        else
        {
            isError = true;
            errorType = "WrongC/错误C";
        }

        if (PendingHoldIndex != null && PendingHoldIndex.Count > 0)
        {
            List<int> pendingCopy = new List<int>(PendingHoldIndex);

            for (int i = 0; i < pendingCopy.Count; i++)
            {
                ConfirmTest1TargetByIndex(pendingCopy[i]);
            }
        }

        if (shouldConfirmCurrentTarget)
        {
            ConfirmTest1TargetByIndex(currentIndex);
        }

        if (PendingHoldIndex != null)
        {
            PendingHoldIndex.Clear();
        }

        string stateAfter = "Invalid/无效目标";

        if (currentIndex >= 0)
        {
            stateAfter = GetTest1TargetStateName(currentIndex);
        }

        RecordTest1OperationEvent(
            "C",
            currentIndex,
            stateBefore,
            stateAfter,
            isError,
            errorType
        );
    }

    private void ConfirmTest1TargetByIndex(int index)
    {
        if (!IsValidTest1Index(index))
            return;

        RemoveIndexFromList(BaseHoldIndex, index);
        RemoveIndexFromList(BaseHighlightIndex, index);
        RemoveIndexFromList(PendingHoldIndex, index);

        AddIndexToList(ConfirmedIndex, index);

        ExecuteTargetVisualFeedback(index, "C");
    }

    private void ExecutePlusFunction(GameObject targetObject)
    {
        ExecuteTest2ScaleOperation(targetObject, true);
    }

    private void ExecuteMinusFunction(GameObject targetObject)
    {
        ExecuteTest2ScaleOperation(targetObject, false);
    }

    private void ExecuteTest2ScaleOperation(GameObject targetObject, bool scaleUp)
    {
        int index = GetTest2ItemIndex(targetObject);

        if (index < 0)
            return;

        string operationName = scaleUp ? "+" : "-";

        if (IsTest2ItemFinished(index))
        {
            RecordTest2NoEffectInput(
                operationName,
                index,
                GetTest2PlatformIndexByPlacedItem(index),
                "Scale operation on finished item."
            );

            return;
        }

        string stateBefore = GetTest2ItemStateName(index);
        float scaleBefore = GetTest2ScaleValue(index);

        string errorType;
        bool isError =
            IsTest2ScaleOperationError(
                index,
                scaleUp,
                scaleBefore,
                out errorType
            );

        ChangeTest2ItemScale(index, scaleUp);

        string stateAfter = GetTest2ItemStateName(index);
        float scaleAfter = GetTest2ScaleValue(index);

        RecordTest2TaskOperationEvent(
            operationName,
            index,
            GetTest2PlatformIndexByPlacedItem(index),
            stateBefore,
            stateAfter,
            scaleBefore,
            scaleAfter,
            isError,
            errorType,
            GetTest2ItemDescription(index)
        );

        CheckTest2Finished();
    }

    private void ExecutePFunction(GameObject targetObject)
    {
        int index = GetTest2ItemIndex(targetObject);

        if (index < 0)
            return;

        if (IsTest2ItemFinished(index))
        {
            RecordTest2NoEffectInput(
                "P",
                index,
                GetTest2PlatformIndexByPlacedItem(index),
                "P on finished item."
            );

            return;
        }

        int placedPlatformIndex =
            GetTest2PlatformIndexByPlacedItem(index);

        if (placedPlatformIndex >= 0)
        {
            RecordTest2NoEffectInput(
                "P",
                index,
                placedPlatformIndex,
                "P on placed item."
            );

            return;
        }

        string stateBefore = GetTest2ItemStateName(index);
        float scaleBefore = GetTest2ScaleValue(index);

        bool isError = false;
        string errorType = "None/无";

        if (!IsTest2TaskTargetItem(index))
        {
            isError = true;
            errorType = "WrongP/错误P";
        }

        PickTest2Item(index);

        string stateAfter = GetTest2ItemStateName(index);
        float scaleAfter = GetTest2ScaleValue(index);

        RecordTest2TaskOperationEvent(
            "P",
            index,
            -1,
            stateBefore,
            stateAfter,
            scaleBefore,
            scaleAfter,
            isError,
            errorType,
            GetTest2ItemDescription(index)
        );

        CheckTest2Finished();
    }

    private int GetTest2ItemIndex(GameObject targetObject)
    {
        if (targetObject == null)
            return -1;

        if (Test2Items == null)
            return -1;

        return Test2Items.IndexOf(targetObject);
    }

    private bool IsValidTest2ItemIndex(int index)
    {
        if (Test2Items == null)
            return false;

        if (index < 0 || index >= Test2Items.Count)
            return false;

        if (Test2Items[index] == null)
            return false;

        return true;
    }

    private bool IsValidTest2PlatformIndex(int platformIndex)
    {
        if (Test2TargetPlatformList == null)
            return false;

        if (platformIndex < 0 || platformIndex >= Test2TargetPlatformList.Count)
            return false;

        if (Test2TargetPlatformList[platformIndex] == null)
            return false;

        return true;
    }

    private bool IsValidTest2ScaleRecordIndex(int itemIndex)
    {
        if (Test2ItemsScaleRecord == null)
            return false;

        if (itemIndex < 0 || itemIndex >= Test2ItemsScaleRecord.Count)
            return false;

        return true;
    }

    private bool IsValidTest2ItemDataIndex(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return false;

        if (!IsValidTest2ScaleRecordIndex(itemIndex))
            return false;

        if (Test2ItemShapeIndexList == null ||
            itemIndex < 0 ||
            itemIndex >= Test2ItemShapeIndexList.Count)
            return false;

        if (Test2ItemColorVariantList == null ||
            itemIndex < 0 ||
            itemIndex >= Test2ItemColorVariantList.Count)
            return false;

        if (Test2ItemOriginalPositionList == null ||
            itemIndex < 0 ||
            itemIndex >= Test2ItemOriginalPositionList.Count)
            return false;

        return true;
    }

    private bool TryGetTest2ColorMaterial(int colorIndex, out Material material)
    {
        material = null;

        if (Color_List == null)
            return false;

        if (colorIndex < 0 || colorIndex >= Color_List.Length)
            return false;

        if (Color_List[colorIndex] == null)
            return false;

        material = Color_List[colorIndex];
        return true;
    }

    private Color GetTest2SafeColor(int colorIndex)
    {
        Material material;

        if (TryGetTest2ColorMaterial(colorIndex, out material))
        {
            return material.color;
        }

        return Color.white;
    }

    private int SafeListCount<T>(List<T> list)
    {
        if (list == null)
            return -1;

        return list.Count;
    }

    private void LogTest2DataCounts(string context)
    {
        Debug.Log(
            "[GazeRI][Test2Data] " + context +
            " Items=" + SafeListCount(Test2Items) +
            ", VC=" + SafeListCount(Test2Items_Virtual_Clutch) +
            ", Scale=" + SafeListCount(Test2ItemsScaleRecord) +
            ", Shape=" + SafeListCount(Test2ItemShapeIndexList) +
            ", Color=" + SafeListCount(Test2ItemColorVariantList) +
            ", OriginalPos=" + SafeListCount(Test2ItemOriginalPositionList) +
            ", TargetIndex=" + SafeListCount(Test2TargetIndexList) +
            ", Platform=" + SafeListCount(Test2TargetPlatformList) +
            ", Text=" + SafeListCount(Test2TargetTextList) +
            ", Placed=" + SafeListCount(Test2PlatformPlacedItemIndexList) +
            ", Finished=" + SafeListCount(Test2PlatformFinishedList)
        );
    }

    private bool IsValidTest2PlatformDataIndex(int platformIndex)
    {
        if (!IsValidTest2PlatformIndex(platformIndex))
            return false;

        if (Test2TargetIndexList == null ||
            Test2PlatformPlacedItemIndexList == null ||
            Test2PlatformFinishedList == null)
            return false;

        if (platformIndex < 0 ||
            platformIndex >= Test2TargetIndexList.Count ||
            platformIndex >= Test2PlatformPlacedItemIndexList.Count ||
            platformIndex >= Test2PlatformFinishedList.Count)
            return false;

        int targetIndex = Test2TargetIndexList[platformIndex];

        if (!IsValidTest2ItemDataIndex(targetIndex))
            return false;

        return true;
    }

    private bool IsTest2ItemFinished(int itemIndex)
    {
        if (Test2PlatformPlacedItemIndexList == null ||
            Test2PlatformFinishedList == null)
            return false;

        for (int i = 0; i < Test2PlatformPlacedItemIndexList.Count; i++)
        {
            if (Test2PlatformPlacedItemIndexList[i] == itemIndex &&
                i < Test2PlatformFinishedList.Count &&
                Test2PlatformFinishedList[i])
            {
                return true;
            }
        }

        return false;
    }

    private int GetTest2PlatformIndexByPlacedItem(int itemIndex)
    {
        if (Test2PlatformPlacedItemIndexList == null)
            return -1;

        for (int i = 0; i < Test2PlatformPlacedItemIndexList.Count; i++)
        {
            if (Test2PlatformPlacedItemIndexList[i] == itemIndex)
                return i;
        }

        return -1;
    }

    private void ChangeTest2ItemScale(int itemIndex, bool scaleUp)
    {
        if (!IsValidTest2ItemDataIndex(itemIndex))
        {
            LogTest2DataCounts("ChangeTest2ItemScale invalid item data: " + itemIndex);
            return;
        }

        if (IsTest2ItemFinished(itemIndex))
            return;

        float currentScale = Test2ItemsScaleRecord[itemIndex];
        float newScale = currentScale;

        if (scaleUp)
        {
            if (currentScale >= 2.0f)
            {
                newScale = 2.0f;
            }
            else if (currentScale < 1.0f)
            {
                newScale = currentScale + 0.1f;
            }
            else
            {
                newScale = currentScale + 0.2f;
            }
        }
        else
        {
            if (currentScale <= 0.5f)
            {
                newScale = 0.5f;
            }
            else if (currentScale <= 1.0f)
            {
                newScale = currentScale - 0.1f;
            }
            else
            {
                newScale = currentScale - 0.2f;
            }
        }

        newScale = Mathf.Clamp(newScale, 0.5f, 2.0f);
        newScale = Mathf.Round(newScale * 10f) / 10f;

        Test2ItemsScaleRecord[itemIndex] = newScale;

        ApplyTest2ItemScale(itemIndex);

        int platformIndex =
    GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (platformIndex >= 0 &&
            IsValidTest2PlatformDataIndex(platformIndex))
        {
            UpdateTest2PlatformText(platformIndex);
            CheckTest2PlatformFinished(platformIndex);
        }
    }

    private float GetTest2ShapeAngularSize(int itemIndex)
    {
        if (Test2ItemShapeIndexList == null ||
            itemIndex < 0 ||
            itemIndex >= Test2ItemShapeIndexList.Count)
        {
            return Test2DefaultShapeAngularSize;
        }

        int shapeIndex = Test2ItemShapeIndexList[itemIndex];

        // Capsule and Cylinder are visually taller in Unity.
        if (shapeIndex == 2 || shapeIndex == 3)
        {
            return Test2TallShapeAngularSize;
        }

        return Test2DefaultShapeAngularSize;
    }

    private float CalculateTest2AngularWorldScale(
    float angularSizeDegree,
    float distance)
    {
        return MathF.Tan(angularSizeDegree / 2f * Mathf.Deg2Rad)
            * distance * 2f;
    }

    private float GetTest2ItemScaleDistance(int itemIndex)
    {
        int placedPlatformIndex =
            GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (placedPlatformIndex >= 0 &&
            IsValidTest2PlatformDataIndex(placedPlatformIndex))
        {
            return Test2PlacedItemDisplayDistance;
        }

        return Test2ItemsDistance;
    }

    private void ApplyTest2ItemScale(int itemIndex)
    {
        if (!IsValidTest2ItemDataIndex(itemIndex))
            return;

        float scaleRecord = Test2ItemsScaleRecord[itemIndex];

        float scaleDistance =
            GetTest2ItemScaleDistance(itemIndex);

        float shapeAngularSize =
            GetTest2ShapeAngularSize(itemIndex);

        float changedScale =
            CalculateTest2AngularWorldScale(
                shapeAngularSize * scaleRecord,
                scaleDistance
            );

        GameObject item = Test2Items[itemIndex];

        if (item != null)
        {
            item.transform.localScale =
                new Vector3(changedScale, changedScale, changedScale);
        }

        if (Test2Items_Virtual_Clutch != null &&
            itemIndex >= 0 &&
            itemIndex < Test2Items_Virtual_Clutch.Count &&
            Test2Items_Virtual_Clutch[itemIndex] != null)
        {
            Test2Items_Virtual_Clutch[itemIndex].transform.localScale =
                new Vector3(changedScale, changedScale, changedScale);
        }

        int placedPlatformIndex =
            GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (placedPlatformIndex >= 0 &&
            IsValidTest2PlatformDataIndex(placedPlatformIndex))
        {
            PlaceTest2ItemOnPlatformSurface(
                item,
                Test2TargetPlatformList[placedPlatformIndex]
            );
        }
    }

    private void PickTest2Item(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return;

        if (Test2HeldItemIndex >= 0 && Test2HeldItemIndex != itemIndex)
        {
            ReturnHeldTest2ItemToOriginalPosition();
        }

        int placedPlatformIndex = GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (placedPlatformIndex >= 0)
        {
            ClearTest2PlatformPlacedItem(placedPlatformIndex);
        }

        Test2HeldItemIndex = itemIndex;

        Test2Items[itemIndex].SetActive(false);

        CreateOrUpdateTest2HeldPreview(itemIndex);
    }

    private void ReturnHeldTest2ItemToOriginalPosition()
    {
        if (!IsValidTest2ItemIndex(Test2HeldItemIndex))
        {
            ClearTest2HeldPreview();
            Test2HeldItemIndex = -1;
            return;
        }

        if (Test2ItemOriginalPositionList != null &&
            Test2HeldItemIndex >= 0 &&
            Test2HeldItemIndex < Test2ItemOriginalPositionList.Count)
        {
            Test2Items[Test2HeldItemIndex].transform.position =
                Test2ItemOriginalPositionList[Test2HeldItemIndex];
        }
        ApplyTest2ItemScale(Test2HeldItemIndex);
        Test2Items[Test2HeldItemIndex].SetActive(true);

        ClearTest2HeldPreview();

        Test2HeldItemIndex = -1;
    }

    private void ClearTest2HeldPreview()
    {
        if (Test2HeldPreviewObject != null)
        {
            Destroy(Test2HeldPreviewObject);
            Test2HeldPreviewObject = null;
        }
    }

    private void CreateOrUpdateTest2HeldPreview(int itemIndex)
    {
        ClearTest2HeldPreview();

        if (!IsValidTest2ItemIndex(itemIndex))
            return;

        Transform anchor = GetTest2PreviewAnchor();

        if (anchor == null)
            return;

        GameObject source = Test2Items[itemIndex];

        Test2HeldPreviewObject = Instantiate(source);
        Test2HeldPreviewObject.name = "Test2_Held_Preview_" + source.name;

        Test2HeldPreviewObject.SetActive(true);

        float previewAngularSize = GetTest2ShapeAngularSize(itemIndex);

        float previewWorldScale =
            CalculateTest2AngularWorldScale(
                previewAngularSize,
                Test2PreviewDisplayDistance
            );

        Test2HeldPreviewObject.transform.localScale =
            new Vector3(previewWorldScale, previewWorldScale, previewWorldScale);

        DestroyTest2InteractionComponents(Test2HeldPreviewObject);
        UpdateTest2HeldPreviewTransform();
    }

    private Transform GetTest2PreviewAnchor()
    {
        if (GazeIMU && HandTransform != null)
        {
            return HandTransform;
        }

        if (ObjectPreviewAnchor != null)
        {
            return ObjectPreviewAnchor;
        }

        if (HandTransform != null)
        {
            return HandTransform;
        }

        if (Camera.main != null)
        {
            return Camera.main.transform;
        }

        return null;
    }

    private void UpdateTest2HeldPreviewTransform()
    {
        if (Test2HeldPreviewObject == null)
            return;

        Transform anchor = GetTest2PreviewAnchor();

        if (anchor == null)
            return;

        Test2HeldPreviewObject.transform.position =
            anchor.position +
            anchor.forward.normalized * Test2PreviewForwardDistance;

        Test2HeldPreviewObject.transform.rotation = anchor.rotation;
    }

    private void DestroyTest2InteractionComponents(GameObject obj)
    {
        if (obj == null)
            return;

        EyeTrackingArea area = obj.GetComponent<EyeTrackingArea>();
        if (area != null)
            Destroy(area);

        Angle_Distance angleDistance = obj.GetComponent<Angle_Distance>();
        if (angleDistance != null)
            Destroy(angleDistance);

        LineRenderer line = obj.GetComponent<LineRenderer>();
        if (line != null)
            line.positionCount = 0;

        obj.tag = "Untagged";
    }

    private void ExecuteTest2PlaceFunction(GameObject targetObject)
    {
        int platformIndex = Test2ActivatedPlatformIndex;

        if (platformIndex < 0)
        {
            platformIndex = GetTest2PlatformIndex(targetObject);
        }

        if (!IsValidTest2PlatformDataIndex(platformIndex))
        {
            RecordTest2NoEffectInput(
                "C",
                Test2HeldItemIndex,
                platformIndex,
                "C without valid platform."
            );

            return;
        }

        if (!IsValidTest2ItemIndex(Test2HeldItemIndex))
        {
            RecordTest2NoEffectInput(
                "C",
                Test2HeldItemIndex,
                platformIndex,
                "C without held item."
            );

            return;
        }

        int heldIndex = Test2HeldItemIndex;
        int requiredIndex =
            GetTest2RequiredItemIndexForPlatform(platformIndex);

        string stateBefore = GetTest2ItemStateName(heldIndex);
        float scaleBefore = GetTest2ScaleValue(heldIndex);

        bool isError = heldIndex != requiredIndex;
        string errorType = isError ? "WrongC/错误C" : "None/无";

        PlaceHeldTest2ItemOnPlatform(platformIndex);

        string stateAfter = GetTest2ItemStateName(heldIndex);
        float scaleAfter = GetTest2ScaleValue(heldIndex);

        RecordTest2TaskOperationEvent(
            "C",
            heldIndex,
            platformIndex,
            stateBefore,
            stateAfter,
            scaleBefore,
            scaleAfter,
            isError,
            errorType,
            "RequiredItem=" + requiredIndex + "; HeldItem=" + heldIndex
        );

        CheckTest2Finished();
    }

    private int GetTest2PlatformIndex(GameObject platformObject)
    {
        if (platformObject == null)
            return -1;

        if (Test2TargetPlatformList == null)
            return -1;

        return Test2TargetPlatformList.IndexOf(platformObject);
    }

    private void PlaceTest2ItemOnPlatformSurface(
    GameObject item,
    GameObject platform)
    {
        if (item == null || platform == null)
            return;

        Renderer platformRenderer = platform.GetComponent<Renderer>();
        Renderer itemRenderer = item.GetComponent<Renderer>();

        Vector3 platformCenter = GetObjectCenter(platform);

        float platformTopY = platform.transform.position.y + 0.1f;

        if (platformRenderer != null)
        {
            platformTopY = platformRenderer.bounds.max.y;
        }

        float itemHalfHeight = 0.2f;

        if (itemRenderer != null)
        {
            itemHalfHeight = itemRenderer.bounds.extents.y;
        }

        item.transform.position =
            new Vector3(
                platformCenter.x,
                platformTopY + itemHalfHeight + 0.02f,
                platformCenter.z
            );
    }

    private void PlaceHeldTest2ItemOnPlatform(int platformIndex)
    {
        if (!IsValidTest2PlatformDataIndex(platformIndex))
        {
            LogTest2DataCounts("PlaceHeldTest2ItemOnPlatform invalid platform data: " + platformIndex);
            return;
        }

        if (!IsValidTest2ItemIndex(Test2HeldItemIndex))
            return;

        int heldIndex = Test2HeldItemIndex;

        if (!IsValidTest2ItemDataIndex(heldIndex))
        {
            LogTest2DataCounts("PlaceHeldTest2ItemOnPlatform invalid held item data: " + heldIndex);
            ReturnHeldTest2ItemToOriginalPosition();
            return;
        }

        int requiredIndex = Test2TargetIndexList[platformIndex];

        if (!IsValidTest2ItemDataIndex(requiredIndex))
        {
            LogTest2DataCounts("PlaceHeldTest2ItemOnPlatform invalid required item data: " + requiredIndex);
            ReturnHeldTest2ItemToOriginalPosition();
            return;
        }

        if (heldIndex != requiredIndex)
        {
            ReturnHeldTest2ItemToOriginalPosition();

            Test2ActivatedPlatformIndex = -1;

            UpdateTest2PlatformText(platformIndex);
            return;
        }

        GameObject item = Test2Items[heldIndex];

        if (item == null)
        {
            ReturnHeldTest2ItemToOriginalPosition();
            return;
        }

        item.SetActive(true);

        // 必须先登记为 placed item，再 ApplyTest2ItemScale。
        // 否则 ApplyTest2ItemScale 会继续按远处物体尺寸计算。
        Test2PlatformPlacedItemIndexList[platformIndex] = heldIndex;

        ApplyTest2ItemScale(heldIndex);

        ClearTest2HeldPreview();

        Test2HeldItemIndex = -1;
        Test2ActivatedPlatformIndex = -1;

        UpdateTest2PlatformText(platformIndex);
        CheckTest2PlatformFinished(platformIndex);
    }

    private void ClearTest2PlatformPlacedItem(int platformIndex)
    {
        if (Test2PlatformPlacedItemIndexList == null)
            return;

        if (platformIndex < 0 || platformIndex >= Test2PlatformPlacedItemIndexList.Count)
            return;

        Test2PlatformPlacedItemIndexList[platformIndex] = -1;

        if (Test2PlatformFinishedList != null &&
            platformIndex >= 0 &&
            platformIndex < Test2PlatformFinishedList.Count)
        {
            Test2PlatformFinishedList[platformIndex] = false;
        }

        UpdateTest2PlatformText(platformIndex);
    }

    private void CheckTest2PlatformFinished(int platformIndex)
    {
        if (!IsValidTest2PlatformDataIndex(platformIndex))
            return;

        int placedIndex = Test2PlatformPlacedItemIndexList[platformIndex];

        if (!IsValidTest2ItemIndex(placedIndex))
            return;

        if (!IsValidTest2ScaleRecordIndex(placedIndex))
            return;

        float scale = Test2ItemsScaleRecord[placedIndex];

        bool scaleCorrect = Mathf.Abs(scale - 1.0f) < 0.01f;

        Test2PlatformFinishedList[platformIndex] = scaleCorrect;

        if (scaleCorrect)
        {
            DisableTest2FinishedItemInteraction(placedIndex);
        }

        UpdateTest2PlatformText(platformIndex);
    }

    private void DisableTest2FinishedItemInteraction(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return;

        EyeTrackingArea area = Test2Items[itemIndex].GetComponent<EyeTrackingArea>();
        if (area != null)
            Destroy(area);

        Angle_Distance angleDistance = Test2Items[itemIndex].GetComponent<Angle_Distance>();
        if (angleDistance != null)
            Destroy(angleDistance);

        if (Test2Items_Virtual_Clutch != null &&
            itemIndex >= 0 &&
            itemIndex < Test2Items_Virtual_Clutch.Count &&
            Test2Items_Virtual_Clutch[itemIndex] != null)
        {
            Test2Items_Virtual_Clutch[itemIndex].SetActive(false);
        }
    }

    private void UpdateTest2PlatformText(int platformIndex)
    {
        if (Test2TargetIndexList == null ||
            Test2TargetTextList == null ||
            Test2ItemsScaleRecord == null ||
            Test2ItemColorVariantList == null ||
            Test2ItemShapeIndexList == null)
            return;

        if (platformIndex < 0 ||
            platformIndex >= Test2TargetIndexList.Count ||
            platformIndex >= Test2TargetTextList.Count)
            return;

        if (Test2TargetTextList[platformIndex] == null)
            return;

        int targetIndex = Test2TargetIndexList[platformIndex];

        if (targetIndex < 0 ||
            targetIndex >= Test2ItemColorVariantList.Count ||
            targetIndex >= Test2ItemShapeIndexList.Count)
            return;

        string baseText =
            GetTest2ColorName(Test2ItemColorVariantList[targetIndex]) + " " +
            GetTest2ShapeName(Test2ItemShapeIndexList[targetIndex]);

        TextMeshPro tmp =
            Test2TargetTextList[platformIndex].GetComponent<TextMeshPro>();

        if (tmp == null)
            return;

        int placedIndex = -1;

        if (Test2PlatformPlacedItemIndexList != null &&
            platformIndex >= 0 &&
            platformIndex < Test2PlatformPlacedItemIndexList.Count)
        {
            placedIndex = Test2PlatformPlacedItemIndexList[platformIndex];
        }

        if (placedIndex < 0)
        {
            tmp.text = baseText + " NO";
            return;
        }

        if (!IsValidTest2ScaleRecordIndex(placedIndex))
        {
            tmp.text = baseText + " NO";
            return;
        }

        float scale = Test2ItemsScaleRecord[placedIndex];
        bool scaleCorrect = Mathf.Abs(scale - 1.0f) < 0.01f;

        string scaleMark = scaleCorrect ? "OK" : "NO";

        tmp.text = baseText + " OK\n" + "Scale: " + scale.ToString("F2") + " " + scaleMark;
    }

    private void DwellTest2SelectTargetSystem(
    Vector3 Org,
    Vector3 Vec,
    float TimeLength)
    {
        GameObject result = null;
        bool resultIsPlatform = false;
        int resultIndex = -1;

        if (IsValidTest2ItemIndex(Test2HeldItemIndex))
        {
            int platformIndex = GetLookingTest2PlatformIndex(Org, Vec);

            if (platformIndex >= 0)
            {
                result = Test2TargetPlatformList[platformIndex];
                resultIsPlatform = true;
                resultIndex = platformIndex;
            }
        }

        if (result == null)
        {
            int itemIndex = GetLookingTest2ItemIndex(Org, Vec);

            if (itemIndex >= 0)
            {
                result = Test2Items[itemIndex];
                resultIsPlatform = false;
                resultIndex = itemIndex;
            }
        }

        if (result == null)
        {
            ClearDwellTargetState(false);
            return;
        }

        bool activatedBefore = DwellTargetActivated;

        UpdateDwellCandidate(Org, Vec, result, TimeLength);

        if (activatedBefore || !DwellTargetActivated)
            return;

        if (dwellRing != null)
        {
            dwellRing.ConsumeCompleteSignal();
            dwellRing.DeactivateDwell();
        }

        if (resultIsPlatform)
        {
            Test2ActivatedPlatformIndex = resultIndex;

            RecordTest2ProcessEvent(
                "PlatformActivation",
                "",
                -1,
                resultIndex,
                "Dwell platform activation."
            );

            ExecuteTest2PlaceFunction(result);

            ClearDwellTargetState(false);
        }
        else
        {
            RecordTest2ProcessEvent(
        "ItemActivation",
        "",
        resultIndex,
        -1,
        "Dwell item activation."
    );

            OpenTest2DwellItemFunctionMenu(
                Org,
                Vec,
                resultIndex,
                result
            );
        }
    }

    private void DwellTest2SelectItemOnlySystem(
    Vector3 Org,
    Vector3 Vec,
    float TimeLength)
    {
        int itemIndex = GetLookingTest2ItemIndex(Org, Vec);

        if (itemIndex < 0)
        {
            ClearDwellTargetState(false);
            return;
        }

        GameObject result = Test2Items[itemIndex];

        bool activatedBefore = DwellTargetActivated;

        UpdateDwellCandidate(Org, Vec, result, TimeLength);

        if (activatedBefore || !DwellTargetActivated)
            return;

        if (dwellRing != null)
        {
            dwellRing.ConsumeCompleteSignal();
            dwellRing.DeactivateDwell();
        }

        string activationNote = "Item-only activation.";

        if (GazeIMU)
        {
            activationNote = "GazeIMU item activation.";
        }
        else if (EyeShadow)
        {
            activationNote = "EyeShadow item activation.";
        }

        RecordTest2ProcessEvent(
            "ItemActivation",
            "",
            itemIndex,
            -1,
            activationNote
        );

        if (GazeIMU)
        {
            GazeIMUActivatedObject = result;
        }
        else if (GazeHand)
        {
            GazeHandActivatedObject = result;
        }
        else if (EyeShadow)
        {
            ActivateTest2EyeShadowVirtualClutch(
                Org,
                Vec,
                result
            );
        }
    }

    private void DwellTest2SelectItemOrPlatformForGestureSystem(
    Vector3 Org,
    Vector3 Vec,
    float TimeLength)
    {
        bool isHoldingItem =
            IsValidTest2ItemIndex(Test2HeldItemIndex);

        float angleThreshold =
            GazeHandTest2MinAngle;

        GameObject result = null;
        bool resultIsPlatform = false;
        int resultIndex = -1;

        if (isHoldingItem)
        {
            int platformIndex =
                GetLookingTest2PlatformIndex(
                    Org,
                    Vec,
                    angleThreshold
                );

            if (platformIndex >= 0 &&
                IsValidTest2PlatformDataIndex(platformIndex))
            {
                result = Test2TargetPlatformList[platformIndex];
                resultIsPlatform = true;
                resultIndex = platformIndex;
            }
        }

        if (result == null)
        {
            int itemIndex =
                GetLookingTest2ItemIndex(
                    Org,
                    Vec,
                    angleThreshold
                );

            if (itemIndex >= 0 &&
                IsValidTest2ItemDataIndex(itemIndex))
            {
                result = Test2Items[itemIndex];
                resultIsPlatform = false;
                resultIndex = itemIndex;
            }
        }

        if (result == null)
        {
            ClearDwellTargetState(false);
            return;
        }

        bool activatedBefore = DwellTargetActivated;

        UpdateDwellCandidate(
            Org,
            Vec,
            result,
            TimeLength
        );

        if (activatedBefore || !DwellTargetActivated)
            return;

        if (dwellRing != null)
        {
            dwellRing.ConsumeCompleteSignal();
            dwellRing.DeactivateDwell();
        }

        if (resultIsPlatform)
        {
            Test2ActivatedPlatformIndex = resultIndex;
            GazeHandActivatedObject = null;

            RecordTest2ProcessEvent(
                "PlatformActivation",
                "",
                -1,
                resultIndex,
                "GazeHand platform activation."
            );

            ShowExperimentInfo("Platform activated. Use Okay to place.");
        }
        else
        {
            GazeHandActivatedObject = result;
            Test2ActivatedPlatformIndex = -1;

            RecordTest2ProcessEvent(
                "ItemActivation",
                "",
                resultIndex,
                -1,
                "GazeHand item activation."
            );

            ShowExperimentInfo("Item activated.");
        }
    }

    private void UpdateDwellCandidate(
    Vector3 Org,
    Vector3 Vec,
    GameObject result,
    float TimeLength)
    {
        if (result == null)
            return;

        if (SelectedObj != null && SelectedObj != result.transform)
        {
            SelectedObj = result.transform;
            DWELL_START_TIME = System.DateTime.Now;
            DwellTargetActivated = false;

            GazeIMUActivatedObject = null;
            GazeHandActivatedObject = null;

            SetDwellRingTime(TimeLength);

            if (dwellRing != null)
            {
                dwellRing.DeactivateDwell();
            }
        }
        else if (SelectedObj == null)
        {
            SelectedObj = result.transform;
            DWELL_START_TIME = System.DateTime.Now;
            DwellTargetActivated = false;

            GazeIMUActivatedObject = null;
            GazeHandActivatedObject = null;

            SetDwellRingTime(TimeLength);
        }

        Vector3 dwellAnchor =
            GetTest2InteractionAnchor(
                result,
                Org,
                Vec
            );

        LastDwellActivationPosition = dwellAnchor;

        if (dwellRing != null)
        {
            dwellRing.UpdateDwell(dwellAnchor);
        }

        double timeLength =
            GET_SUB_SECONDS(DWELL_START_TIME, System.DateTime.Now);

        if (!DwellTargetActivated && timeLength >= TimeLength)
        {
            DwellTargetActivated = true;
        }
    }

    private int GetLookingTest2ItemIndex(Vector3 Org, Vector3 Vec)
    {
        return GetLookingTest2ItemIndex(
            Org,
            Vec,
            Gaze_Min_Angle
        );
    }

    private int GetLookingTest2ItemIndex(
        Vector3 Org,
        Vector3 Vec,
        float angleThreshold)
    {
        if (Test2Items == null)
            return -1;

        angleThreshold =
            Mathf.Max(0.1f, angleThreshold);

        int resultIndex = -1;
        float bestAngle = float.MaxValue;

        for (int i = 0; i < Test2Items.Count; i++)
        {
            if (!IsValidTest2ItemIndex(i))
                continue;

            if (IsTest2ItemFinished(i))
                continue;

            if (!Test2Items[i].activeSelf)
                continue;

            Angle_Distance angleDistance =
                Test2Items[i].GetComponent<Angle_Distance>();

            if (angleDistance == null)
                continue;

            float data =
                angleDistance.Return_Dis_and_Ang(
                    Org,
                    Vec
                );

            if (data <= angleThreshold &&
                data < bestAngle)
            {
                bestAngle = data;
                resultIndex = i;
            }
        }

        return resultIndex;
    }

    private int GetLookingTest2PlatformIndex(Vector3 Org, Vector3 Vec)
    {
        return GetLookingTest2PlatformIndex(
            Org,
            Vec,
            Gaze_Min_Angle
        );
    }

    private int GetLookingTest2PlatformIndex(
        Vector3 Org,
        Vector3 Vec,
        float angleThreshold)
    {
        if (Test2TargetPlatformList == null)
            return -1;

        angleThreshold =
            Mathf.Max(0.1f, angleThreshold);

        int resultIndex = -1;
        float bestAngle = float.MaxValue;

        for (int i = 0; i < Test2TargetPlatformList.Count; i++)
        {
            if (!IsValidTest2PlatformIndex(i))
                continue;

            if (Test2PlatformFinishedList != null &&
                i < Test2PlatformFinishedList.Count &&
                Test2PlatformFinishedList[i])
            {
                continue;
            }

            Angle_Distance angleDistance =
                Test2TargetPlatformList[i].GetComponent<Angle_Distance>();

            if (angleDistance == null)
                continue;

            float data =
                angleDistance.Return_Dis_and_Ang(
                    Org,
                    Vec
                );

            if (data <= angleThreshold &&
                data < bestAngle)
            {
                bestAngle = data;
                resultIndex = i;
            }
        }

        return resultIndex;
    }

    private int GetCurrentGazeHandTest2PlatformIndexForPlace()
    {
        if (!HasLastInputRay)
            return -1;

        int platformIndex =
            GetLookingTest2PlatformIndex(
                LastInputOriginWorld,
                LastInputDirectionWorld,
                GazeHandTest2MinAngle
            );

        if (!IsValidTest2PlatformDataIndex(platformIndex))
            return -1;

        return platformIndex;
    }

    private void OpenTest2DwellItemFunctionMenu(
    Vector3 Org,
    Vector3 Vec,
    int itemIndex,
    GameObject targetObject)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return;

        string[] optionNames = GetTest2OptionNamesForItem(itemIndex);

        if (optionNames == null || optionNames.Length == 0)
            return;

        Vector3 menuCenter = GetObjectCenter(targetObject);

        Display_Function_Option_Menu(
            Org,
            Vec,
            menuCenter,
            targetObject,
            targetObject,
            optionNames,
            Function_Option_Live_Time,
            EyeShadowVirtualSelectTimeLength,
            true,
            false
        );
    }

    private string[] GetTest2OptionNamesForItem(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return null;

        if (IsTest2ItemFinished(itemIndex))
            return null;

        int placedPlatformIndex = GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (placedPlatformIndex >= 0)
        {
            return Test2PlacedObjectOptionNames;
        }

        return Test2ObjectOptionNames;
    }

    private void EyeShadowTest2SelectTargetSystem(
    Vector3 Org,
    Vector3 Vec)
    {
        bool functionOptionHasFocus = false;

        if (Active_Function_Option_Menu)
        {
            functionOptionHasFocus = ShouldKeepFunctionOptionAlive(Org, Vec);
        }

        bool virtualClutchHasFocus =
            IsLookingAtAnyActiveEyeShadowVirtualClutch(Org, Vec);

        if (!functionOptionHasFocus && !virtualClutchHasFocus)
        {
            if (IsValidTest2ItemIndex(Test2HeldItemIndex))
            {
                int platformIndex = GetLookingTest2PlatformIndex(Org, Vec);

                if (platformIndex >= 0)
                {
                    OpenTest2EyeShadowPlatformPlaceMenu(
                        Org,
                        Vec,
                        platformIndex
                    );

                    SelectedObj = null;
                    DwellTargetActivated = false;
                    DWELL_START_TIME = System.DateTime.Now;

                    UpdateEyeShadowVirtualClutchList(Org, Vec);
                    return;
                }
            }

            DwellTest2SelectItemOnlySystem(
                Org,
                Vec,
                EyeShadowSelectTimeLength
            );
        }
        else
        {
            SelectedObj = null;
            DwellTargetActivated = false;
            DWELL_START_TIME = System.DateTime.Now;
        }

        UpdateEyeShadowVirtualClutchList(Org, Vec);
    }

    private void ActivateTest2EyeShadowVirtualClutch(
    Vector3 Org,
    Vector3 Vec,
    GameObject originalObject)
    {
        if (originalObject == null)
            return;

        int index = GetTest2ItemIndex(originalObject);

        if (index < 0)
            return;

        if (IsTest2ItemFinished(index))
            return;

        if (Test2Items_Virtual_Clutch == null ||
            index >= Test2Items_Virtual_Clutch.Count)
            return;

        GameObject virtualObject = Test2Items_Virtual_Clutch[index];

        if (virtualObject == null)
            return;

        int placedPlatformIndex =
            GetTest2PlatformIndexByPlacedItem(index);

        Vector3 originalCenter =
            GetObjectCenter(originalObject);

        Vector3 virtualPos;

        if (placedPlatformIndex >= 0)
        {
            virtualPos =
                GetTest2PlacedItemEyeShadowVirtualClutchPosition(
                    Org,
                    Vec,
                    originalObject
                );
        }
        else
        {
            virtualPos =
                GetEyeShadowVirtualClutchPosition(
                    Org,
                    Vec,
                    originalCenter,
                    Test2Background_Pos,
                    Test2ItemsDistance
                );
        }

        EyeShadowVirtualClutchState existingState =
            GetEyeShadowVirtualClutchStateByIndex(index);

        if (existingState != null)
        {
            existingState.keepTime = System.DateTime.Now;
            existingState.selectStartTime = System.DateTime.Now;

            existingState.virtualObject.transform.position = virtualPos;

            SetObjectAlpha(existingState.virtualObject, 1f);
            existingState.virtualObject.SetActive(true);

            ResetEyeShadowVirtualClutchLine(
                existingState.originalObject,
                existingState.virtualObject
            );

            SelectedObj = originalObject.transform;
            DwellTargetActivated = true;
            DWELL_START_TIME = System.DateTime.Now;

            RecordTest2ProcessEvent(
            "VirtualClutchActivated",
            "",
            index,
            GetTest2PlatformIndexByPlacedItem(index),
            "EyeShadow virtual clutch refreshed."
            );

            return;
        }

        virtualObject.transform.position = virtualPos;
        SetObjectAlpha(virtualObject, 1f);
        virtualObject.SetActive(true);

        ResetEyeShadowVirtualClutchLine(
            originalObject,
            virtualObject
        );

        EyeShadowVirtualClutchState state =
            new EyeShadowVirtualClutchState();

        state.index = index;
        state.originalObject = originalObject;
        state.virtualObject = virtualObject;
        state.selectStartTime = System.DateTime.Now;
        state.keepTime = System.DateTime.Now;

        ActiveEyeShadowVirtualClutchList.Add(state);

        RecordTest2ProcessEvent(
            "VirtualClutchActivated",
            "",
            index,
            placedPlatformIndex,
            "EyeShadow virtual clutch created."
        );

        SelectedObj = originalObject.transform;
        DwellTargetActivated = true;
        DWELL_START_TIME = System.DateTime.Now;
    }

    private void OpenTest2EyeShadowPlatformPlaceMenu(
    Vector3 Org,
    Vector3 Vec,
    int platformIndex)
    {
        if (!IsValidTest2PlatformDataIndex(platformIndex))
            return;

        Test2ActivatedPlatformIndex = platformIndex;

        RecordTest2ProcessEvent(
            "PlatformActivation",
            "",
            -1,
            platformIndex,
            "EyeShadow platform activation."
        );

        GameObject platform = Test2TargetPlatformList[platformIndex];

        Vector3 menuCenter = GetObjectCenter(platform);

        Display_Function_Option_Menu(
            Org,
            Vec,
            menuCenter,
            platform,
            platform,
            Test2PlaceOptionNames,
            Function_Option_Live_Time,
            EyeShadowVirtualSelectTimeLength,
            true,
            false
        );
    }

    private void ExecuteTargetVisualFeedback(int index, string optionName)
    {
        if (!IsValidTest1Index(index))
            return;

        GameObject targetObject = BaseItems[index];

        if (targetObject == null)
            return;

        ETObject etObject = targetObject.GetComponent<ETObject>();

        if (optionName == "S")
        {
            if (etObject != null)
            {
                etObject.DwellFoused();
            }

            SetPairedVirtualClutchColor(targetObject, DwellFocusColor);
        }
        else if (optionName == "C")
        {
            if (etObject != null)
            {
                etObject.IsFocused();
            }

            SetPairedVirtualClutchColor(targetObject, IsFocusColor);
        }
    }

    private void SetTest1ObjectMaterial(int index, int materialIndex)
    {
        if (!IsValidTest1Index(index))
            return;

        SetObjectMaterial(BaseItems[index], materialIndex);
        SetVirtualClutchMaterialByIndex(index, materialIndex);
    }

    private void SetVirtualClutchMaterialByIndex(int index, int materialIndex)
    {
        if (BaseItems_Virtual_Clutch == null)
            return;

        if (index < 0 || index >= BaseItems_Virtual_Clutch.Count)
            return;

        SetVirtualClutchMaterial(BaseItems_Virtual_Clutch[index], materialIndex);
    }

    private int GetTest1TargetIndex(GameObject targetObject)
    {
        if (targetObject == null)
            return -1;

        if (BaseItems == null)
            return -1;

        return BaseItems.IndexOf(targetObject);
    }

    private bool IsValidTest1Index(int index)
    {
        if (BaseItems == null)
            return false;

        if (index < 0 || index >= BaseItems.Count)
            return false;

        if (BaseItems[index] == null)
            return false;

        return true;
    }

    private void AddIndexToList(List<int> list, int index)
    {
        if (list == null)
            return;

        if (!list.Contains(index))
        {
            list.Add(index);
        }
    }

    private void RemoveIndexFromList(List<int> list, int index)
    {
        if (list == null)
            return;

        if (list.Contains(index))
        {
            list.Remove(index);
        }
    }

    private void CheckTest1Finished()
    {
        if (!Test1Begin)
            return;

        int highlightCount = 0;
        int holdCount = 0;
        int pendingCount = 0;

        if (BaseHighlightIndex != null)
        {
            highlightCount = BaseHighlightIndex.Count;
        }

        if (BaseHoldIndex != null)
        {
            holdCount = BaseHoldIndex.Count;
        }

        if (PendingHoldIndex != null)
        {
            pendingCount = PendingHoldIndex.Count;
        }

        if (highlightCount == 0 && holdCount == 0 && pendingCount == 0)
        {
            FinishTest1Experiment();
        }
    }

    private void FinishTest1Experiment()
    {
        Test1EndTime = System.DateTime.Now;
        Test1CompletionTime = GET_SUB_SECONDS(Test1StartTime, Test1EndTime);

        WriteTest1ResultFile();
        WriteTest1LogFile();

        Test1Begin = false;

        if (Test1Info != null)
        {
            Test1Info.text = "Test1 Finished.";
        }

        Debug.Log("[GazeRI][Test1] Finished. Time = " + Test1CompletionTime);
    }

    private void SetObjectMaterial(GameObject targetObject, int materialIndex)
    {
        if (targetObject == null)
            return;

        if (Color_List == null)
            return;

        if (materialIndex < 0 || materialIndex >= Color_List.Length)
            return;

        if (Color_List[materialIndex] == null)
            return;

        Renderer renderer = targetObject.GetComponent<Renderer>();

        if (renderer != null)
        {
            renderer.material = Color_List[materialIndex];
        }
    }

    private void ClearExperimentTargetState()
    {
        if (PendingHoldIndex != null)
        {
            PendingHoldIndex.Clear();
        }

        if (ConfirmedIndex != null)
        {
            ConfirmedIndex.Clear();
        }
    }

    /***********************************************************************************************************/
    /*****************************************Gaze IMU Functions************************************************/
    /***********************************************************************************************************/
    private bool GazeIMU;
    private const float GazeIMUCommandCooldown = 0.25f;
    private float LastGazeIMUCommandAcceptedTime = -999f;
    private bool GazeHand;

    public void OnbuttonClick_GazeIMU()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Experiment locked.");
            return;
        }

        GazeDwell = false;
        GazeIMU = true;
        GazeHand = false;
        EyeShadow = false;

        ClearDwellTargetState();
        ClearEyeShadowState();

        if (dwellRing != null)
        {
            SetDwellRingTime(GazeGestureActivateTimeLength);
            dwellRing.DeactivateDwell();
        }
    }

    /***********************************************************************************************************/
    /*****************************************Gaze IMU UDP Gesture Logic****************************************/
    /***********************************************************************************************************/
    private void OnUdpGestureReceivedWithLatency(
        GazeRIIMUGesture gesture,
        string rawMessage,
        double latencyMs)
    {
        if (!GazeIMU)
            return;

        if (ExperimentPreparing)
            return;

        if (gesture == GazeRIIMUGesture.None)
            return;

        if (!Test1Build && !Test2Build)
            return;

        string operationName = "";

        if (Test1Build)
        {
            if (!TryGetGazeIMUTest1Operation(gesture, out operationName))
            {
                // Test1 不使用的 IMU 手势直接忽略，不计 NoEffectInput。
                return;
            }

            if (IsGazeIMUCommandInCooldown())
                return;

            LastGazeIMUCommandAcceptedTime = Time.time;

            ExecuteGazeIMUTest1Gesture(
                operationName,
                gesture,
                rawMessage,
                latencyMs
            );

            return;
        }

        if (Test2Build)
        {
            if (!TryGetGazeIMUTest2Operation(gesture, out operationName))
            {
                // Test2 不使用的 IMU 手势直接忽略，不计 NoEffectInput。
                return;
            }

            if (IsGazeIMUCommandInCooldown())
                return;

            LastGazeIMUCommandAcceptedTime = Time.time;

            ExecuteGazeIMUTest2Gesture(
                operationName,
                gesture,
                rawMessage,
                latencyMs
            );

            return;
        }
    }

    private bool IsGazeIMUCommandInCooldown()
    {
        return Time.time < LastGazeIMUCommandAcceptedTime + GazeIMUCommandCooldown;
    }

    private bool TryGetGazeIMUTest1Operation(
        GazeRIIMUGesture gesture,
        out string operationName)
    {
        operationName = "";

        if (gesture == GazeRIIMUGesture.Hold)
        {
            operationName = "H";
            return true;
        }

        if (gesture == GazeRIIMUGesture.Modify)
        {
            operationName = "S";
            return true;
        }

        if (gesture == GazeRIIMUGesture.Confirm)
        {
            operationName = "C";
            return true;
        }

        return false;
    }

    private bool TryGetGazeIMUTest2Operation(
        GazeRIIMUGesture gesture,
        out string operationName)
    {
        operationName = "";

        if (gesture == GazeRIIMUGesture.ScaleUp)
        {
            operationName = "+";
            return true;
        }

        if (gesture == GazeRIIMUGesture.ScaleDown)
        {
            operationName = "-";
            return true;
        }

        if (gesture == GazeRIIMUGesture.PickUp)
        {
            operationName = "P";
            return true;
        }

        if (gesture == GazeRIIMUGesture.PlaceDown)
        {
            operationName = "C";
            return true;
        }

        return false;
    }

    private void ExecuteGazeIMUTest1Gesture(
        string operationName,
        GazeRIIMUGesture gesture,
        string rawMessage,
        double latencyMs)
    {
        if (!Test1Build)
            return;

        SetTest1GestureLogContext(
            "IMU",
            GetGazeIMUHandRoleName(),
            GetGazeIMUGestureLogName(
                gesture,
                rawMessage,
                latencyMs
            )
        );

        try
        {
            GameObject targetObject = GazeIMUActivatedObject;
            int targetIndex = GetTest1TargetIndex(targetObject);

            if (targetObject == null || targetIndex < 0)
            {
                RecordTest1NoEffectInput(
                    operationName,
                    "GazeIMU gesture detected without activated target. " +
                    GetGazeIMULatencyNote(rawMessage, latencyMs)
                );

                Debug.Log(
                    "[GazeRI][GazeIMUTest1] " + operationName +
                    " no-effect: no activated target. " +
                    GetGazeIMULatencyNote(rawMessage, latencyMs)
                );

                return;
            }

            ExecuteFunctionOption(
                operationName,
                targetObject
            );
        }
        finally
        {
            ClearDwellTargetState(false);
            ClearTest1GestureLogContext();
        }
    }

    private void ExecuteGazeIMUTest2Gesture(
        string operationName,
        GazeRIIMUGesture gesture,
        string rawMessage,
        double latencyMs)
    {
        if (!Test2Build)
            return;

        SetTest2GestureLogContext(
            "IMU",
            GetGazeIMUHandRoleName(),
            GetGazeIMUGestureLogName(
                gesture,
                rawMessage,
                latencyMs
            )
        );

        Debug.Log(
            "[GazeRI][GazeIMUTest2] Gesture received. " +
            "Operation=" + operationName +
            ", Gesture=" + gesture +
            ", Raw=" + rawMessage +
            ", LatencyMs=" + FormatGazeIMULatency(latencyMs) +
            ", HeldItem=" + Test2HeldItemIndex +
            ", ActivatedPlatform=" + Test2ActivatedPlatformIndex
        );

        try
        {
            if (operationName == "C")
            {
                if (!IsValidTest2ItemIndex(Test2HeldItemIndex))
                {
                    Test2ActivatedPlatformIndex = -1;
                    ShowExperimentInfo("No held item.");

                    RecordTest2NoEffectInput(
                        "C",
                        Test2HeldItemIndex,
                        -1,
                        "GazeIMU PlaceDown detected without held item. " +
                        GetGazeIMULatencyNote(rawMessage, latencyMs)
                    );

                    Debug.Log("[GazeRI][GazeIMUTest2] C no-effect: no held item.");
                    return;
                }

                if (!IsValidTest2PlatformDataIndex(Test2ActivatedPlatformIndex))
                {
                    ShowExperimentInfo("Look at a platform and use PlaceDown.");

                    RecordTest2NoEffectInput(
                        "C",
                        Test2HeldItemIndex,
                        Test2ActivatedPlatformIndex,
                        "GazeIMU PlaceDown detected without activated platform. " +
                        GetGazeIMULatencyNote(rawMessage, latencyMs)
                    );

                    Debug.Log(
                        "[GazeRI][GazeIMUTest2] C no-effect: no activated platform."
                    );

                    return;
                }

                int platformIndex = Test2ActivatedPlatformIndex;

                Debug.Log(
                    "[GazeRI][GazeIMUTest2] C execute. " +
                    "HeldItem=" + Test2HeldItemIndex +
                    ", Platform=" + platformIndex +
                    ", RequiredItem=" + Test2TargetIndexList[platformIndex]
                );

                ExecuteTest2PlaceFunction(
                    Test2TargetPlatformList[platformIndex]
                );

                return;
            }

            GameObject targetObject = GazeIMUActivatedObject;
            int itemIndex = GetTest2ItemIndex(targetObject);

            if (!IsValidTest2ItemDataIndex(itemIndex))
            {
                ShowExperimentInfo("No activated item.");

                RecordTest2NoEffectInput(
                    operationName,
                    -1,
                    -1,
                    "GazeIMU gesture detected without activated item. " +
                    GetGazeIMULatencyNote(rawMessage, latencyMs)
                );

                Debug.Log(
                    "[GazeRI][GazeIMUTest2] " + operationName +
                    " no-effect: no activated item."
                );

                return;
            }

            ExecuteFunctionOption(
                operationName,
                targetObject
            );
        }
        finally
        {
            ClearDwellTargetState(false);
            Test2ActivatedPlatformIndex = -1;
            ClearTest2GestureLogContext();
        }
    }

    private void DwellTest2SelectItemOrPlatformForIMUSystem(
        Vector3 Org,
        Vector3 Vec,
        float TimeLength)
    {
        bool isHoldingItem =
            IsValidTest2ItemIndex(Test2HeldItemIndex);

        float angleThreshold =
            GazeHandTest2MinAngle;

        GameObject result = null;
        bool resultIsPlatform = false;
        int resultIndex = -1;

        if (isHoldingItem)
        {
            int platformIndex =
                GetLookingTest2PlatformIndex(
                    Org,
                    Vec,
                    angleThreshold
                );

            if (platformIndex >= 0 &&
                IsValidTest2PlatformDataIndex(platformIndex))
            {
                result = Test2TargetPlatformList[platformIndex];
                resultIsPlatform = true;
                resultIndex = platformIndex;
            }
        }

        if (result == null)
        {
            int itemIndex =
                GetLookingTest2ItemIndex(
                    Org,
                    Vec,
                    angleThreshold
                );

            if (itemIndex >= 0 &&
                IsValidTest2ItemDataIndex(itemIndex))
            {
                result = Test2Items[itemIndex];
                resultIsPlatform = false;
                resultIndex = itemIndex;
            }
        }

        if (result == null)
        {
            ClearDwellTargetState(false);
            return;
        }

        bool activatedBefore = DwellTargetActivated;

        UpdateDwellCandidate(
            Org,
            Vec,
            result,
            TimeLength
        );

        if (activatedBefore || !DwellTargetActivated)
            return;

        if (dwellRing != null)
        {
            dwellRing.ConsumeCompleteSignal();
            dwellRing.DeactivateDwell();
        }

        if (resultIsPlatform)
        {
            Test2ActivatedPlatformIndex = resultIndex;
            GazeIMUActivatedObject = null;

            RecordTest2ProcessEvent(
                "PlatformActivation",
                "",
                -1,
                resultIndex,
                "GazeIMU platform activation."
            );

            ShowExperimentInfo("Platform activated. Use PlaceDown to place.");

            Debug.Log(
                "[GazeRI][GazeIMUTest2] Platform activated. " +
                "Platform=" + resultIndex +
                ", HeldItem=" + Test2HeldItemIndex +
                ", RequiredItem=" + Test2TargetIndexList[resultIndex]
            );
        }
        else
        {
            GazeIMUActivatedObject = result;
            Test2ActivatedPlatformIndex = -1;

            RecordTest2ProcessEvent(
                "ItemActivation",
                "",
                resultIndex,
                -1,
                "GazeIMU item activation."
            );

            ShowExperimentInfo("Item activated.");

            Debug.Log(
                "[GazeRI][GazeIMUTest2] Item activated. " +
                "Item=" + resultIndex +
                ", IsHoldingItem=" + isHoldingItem
            );
        }
    }

    private void RecordTest1NoEffectInput(
    string operationName,
    string note)
    {
        if (!Test1Begin)
        {
            ShowExperimentInfo("No activated target.");
            return;
        }

        Test1NoEffectInputCount++;

        double elapsed =
            GET_SUB_SECONDS(
                Test1StartTime,
                System.DateTime.Now
            );

        string line =
            elapsed.ToString("F3") + "," +
            GetCurrentTechniqueName() + "," +
            GetCurrentTriggerTypeName() + "," +
            Test1CurrentInputHandForLog + "," +
            Test1CurrentHandRoleForLog + "," +
            Test1CurrentGestureNameForLog + "," +
            operationName + "," +
            -1 + "," +
            "NoActivatedTarget/无激活目标" + "," +
            "NoEffectInput/无效输入" + "," +
            false + "," +
            "None/无";

        Test1OperationEventLog.Add(line);

        Debug.Log(
            "[GazeRI][Test1] NoEffectInput recorded. " +
            "Operation=" + operationName + ", " +
            note
        );
    }

    private string GetGazeIMUHandRoleName()
    {
        if (HandTransform == null)
            return "None/无";

        if (HandTransform.gameObject == null)
            return "None/无";

        return HandTransform.gameObject.name;
    }

    private string GetGazeIMUGestureLogName(
        GazeRIIMUGesture gesture,
        string rawMessage,
        double latencyMs)
    {
        string rawName = GetGazeIMURawGestureName(rawMessage);

        return
            rawName + "/" + gesture +
            "; Raw=" + rawMessage +
            "; LatencyMs=" + FormatGazeIMULatency(latencyMs);
    }

    private string GetGazeIMURawGestureName(string rawMessage)
    {
        if (string.IsNullOrEmpty(rawMessage))
            return "UnknownRaw";

        string rawId = rawMessage;

        int splitIndex = rawMessage.IndexOf('|');

        if (splitIndex >= 0)
        {
            rawId = rawMessage.Substring(0, splitIndex);
        }

        rawId = rawId.Trim();

        if (rawId == "0")
            return "Rest";

        if (rawId == "1")
            return "Click";

        if (rawId == "2")
            return "DoubleClick";

        if (rawId == "3")
            return "ZSharp";

        if (rawId == "4")
            return "WSharp";

        if (rawId == "5")
            return "LeftSwipe";

        if (rawId == "6")
            return "RightSwipe";

        if (rawId == "7")
            return "ESharp";

        if (rawId == "8")
            return "Other";

        return "UnknownRaw";
    }

    private string GetGazeIMULatencyNote(
        string rawMessage,
        double latencyMs)
    {
        return
            "Raw=" + rawMessage +
            "; LatencyMs=" + FormatGazeIMULatency(latencyMs);
    }

    private string FormatGazeIMULatency(double latencyMs)
    {
        if (latencyMs < 0.0)
            return "NA";

        return latencyMs.ToString("F3");
    }

    public void OnbuttonClick_GazeHand()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Experiment locked.");
            return;
        }

        GazeDwell = false;
        GazeIMU = false;
        GazeHand = true;
        EyeShadow = false;

        ClearDwellTargetState();
        ClearEyeShadowState();

        if (dwellRing != null)
        {
            SetDwellRingTime(GazeGestureActivateTimeLength);
            dwellRing.DeactivateDwell();
        }
    }

    public void OnPicoHandPoseDebugDetected(string handSide, string gestureName)
    {
        OnPicoHandPoseDebugDetected(
            handSide,
            "UnknownRole",
            gestureName
        );
    }

    public void OnPicoHandPoseDebugDetected(
        string handSide,
        string handRole,
        string gestureName)
    {
        if (string.IsNullOrEmpty(handSide))
        {
            handSide = "UnknownHand";
        }

        if (string.IsNullOrEmpty(handRole))
        {
            handRole = "UnknownRole";
        }

        if (string.IsNullOrEmpty(gestureName))
        {
            gestureName = "UnknownGesture";
        }

        string message =
            "PICO Hand Pose Detected\n" +
            "Hand: " + handSide + "\n" +
            "Role: " + handRole + "\n" +
            "Gesture: " + gestureName + "\n" +
            "Time: " + Time.time.ToString("F2") + "\n" +
            "Frame: " + Time.frameCount;

        Debug.Log("[GazeRI][PICOHandPose] " + message.Replace("\n", " | "));

        UpdateDebugStatus(message);

        if (SceneManager.GetActiveScene().name != "GazeHandTestEnv")
        {
            return;
        }

        if (handRole == "ControlHand")
        {
            HandleGazeHandControlGesture(gestureName);
            return;
        }

        if (handRole == "DominantHand")
        {
            HandleGazeHandDominantGesture(
                handSide,
                handRole,
                gestureName
            );

            return;
        }

        Debug.LogWarning(
            "[GazeRI][PICOHandPose] Unknown hand role. " +
            "Hand=" + handSide +
            ", Role=" + handRole +
            ", Gesture=" + gestureName
        );
    }

    public void OnPicoHandGestureHoldProgress(
    string handSide,
    string handRole,
    string gestureName,
    float holdElapsed,
    float holdRequired,
    bool candidateActive)
    {
        if (SceneManager.GetActiveScene().name != "GazeHandTestEnv")
            return;

        if (handRole != "ControlHand")
            return;

        if (ExperimentPreparing || Test1Begin || Test2Begin)
            return;

        TMP_Text infoText = GetControlGestureInfoText(gestureName);

        if (infoText == null)
            return;

        string actionName = GetControlGestureActionName(gestureName);

        if (!candidateActive)
        {
            infoText.text =
                actionName + "\n" +
                "Gesture canceled.";

            return;
        }

        float elapsed = Mathf.Clamp(holdElapsed, 0f, holdRequired);
        float remaining = Mathf.Max(0f, holdRequired - holdElapsed);

        infoText.text =
            actionName + "\n" +
            "Hand: " + handSide + "\n" +
            "Gesture: " + gestureName + "\n" +
            "Hold: " + elapsed.ToString("F2") + " / " + holdRequired.ToString("F2") + "s\n" +
            "Remaining: " + remaining.ToString("F2") + "s";
    }

    private TMP_Text GetControlGestureInfoText(string gestureName)
    {
        if (gestureName == "Second")
        {
            return Test2Info;
        }

        if (gestureName == "Okay" && Test2Build)
        {
            return Test2Info;
        }

        return Test1Info;
    }

    private string GetControlGestureActionName(string gestureName)
    {
        if (gestureName == "Four")
        {
            return "Return Previous Scene";
        }

        if (gestureName == "First")
        {
            return "Build Test1";
        }

        if (gestureName == "Okay")
        {
            if (Test2Build)
            {
                return "Begin Test2";
            }

            if (Test1Build)
            {
                return "Begin Test1";
            }

            return "Begin Experiment";
        }

        if (gestureName == "Second")
        {
            return "Build Test2";
        }

        if (gestureName == "ThumbUp")
        {
            return "Reserved Control Gesture";
        }

        return "Unknown Control Gesture";
    }

    private void HandleGazeHandControlGesture(string gestureName)
    {
        if (gestureName == "Four")
        {
            OnButtonClick_Return_Previous_Scene();
            return;
        }

        if (gestureName == "First")
        {
            OnButtonClick_Build_Test1_Scene();
            return;
        }

        if (gestureName == "Okay")
        {
            if (Test2Build && !Test1Build)
            {
                OnButtonClick_Begin_Test2();
                return;
            }

            if (Test1Build && !Test2Build)
            {
                OnButtonClick_Begin_Test1();
                return;
            }

            ShowExperimentInfo("Build Test1 or Test2 first.");
            return;
        }

        if (gestureName == "Second")
        {
            OnButtonClick_Build_Test2_Scene();
            return;
        }

        if (gestureName == "ThumbUp")
        {
            ShowExperimentInfo("Control ThumbUp is reserved.");
            return;
        }
    }

    private void HandleGazeHandDominantGesture(
    string handSide,
    string handRole,
    string gestureName)
    {
        if (!GazeHand)
        {
            return;
        }

        if (Test1Build)
        {
            if (gestureName == "First")
            {
                ExecuteGazeHandTest1Gesture(
                    "H",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            if (gestureName == "ThumbUp")
            {
                ExecuteGazeHandTest1Gesture(
                    "S",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            if (gestureName == "Okay")
            {
                ExecuteGazeHandTest1Gesture(
                    "C",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            return;
        }

        if (Test2Build)
        {
            if (gestureName == "First")
            {
                ExecuteGazeHandTest2Gesture(
                    "+",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            if (gestureName == "Four")
            {
                ExecuteGazeHandTest2Gesture(
                    "-",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            if (gestureName == "ThumbUp")
            {
                ExecuteGazeHandTest2Gesture(
                    "P",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            if (gestureName == "Okay")
            {
                ExecuteGazeHandTest2Gesture(
                    "C",
                    handSide,
                    handRole,
                    gestureName
                );

                return;
            }

            return;
        }
    }

    private void ExecuteGazeHandTest1Gesture(
        string operationName,
        string handSide,
        string handRole,
        string gestureName)
    {
        if (!Test1Build)
        {
            ShowExperimentInfo("Test1 is not active.");
            return;
        }

        SetTest1GestureLogContext(
            handSide,
            handRole,
            gestureName
        );

        try
        {
            GameObject targetObject = GazeHandActivatedObject;
            int targetIndex = GetTest1TargetIndex(targetObject);

            if (targetObject == null || targetIndex < 0)
            {
                RecordTest1NoEffectInput(
                    operationName,
                    "GazeHand gesture detected without activated target."
                );

                Debug.Log(
                    "[GazeRI][GazeHandTest1] " + operationName +
                    " no-effect: no activated target."
                );

                return;
            }

            ExecuteFunctionOption(
                operationName,
                targetObject
            );
        }
        finally
        {
            ClearDwellTargetState(false);
            ClearTest1GestureLogContext();
        }
    }

    private void ExecuteGazeHandTest2Gesture(
    string operationName,
    string handSide,
    string handRole,
    string gestureName)
    {
        if (!Test2Build)
        {
            ShowExperimentInfo("Test2 is not active.");
            return;
        }

        SetTest2GestureLogContext(
            handSide,
            handRole,
            gestureName
        );

        Debug.Log(
            "[GazeRI][GazeHandTest2] Gesture received. " +
            "Operation=" + operationName +
            ", Gesture=" + gestureName +
            ", Hand=" + handSide +
            ", Role=" + handRole +
            ", HeldItem=" + Test2HeldItemIndex +
            ", ActivatedPlatform=" + Test2ActivatedPlatformIndex
        );

        try
        {
            if (operationName == "C")
            {
                if (!IsValidTest2ItemIndex(Test2HeldItemIndex))
                {
                    Test2ActivatedPlatformIndex = -1;
                    ShowExperimentInfo("No held item.");

                    RecordTest2NoEffectInput(
                        "C",
                        Test2HeldItemIndex,
                        -1,
                        "GazeHand Okay detected without held item."
                    );

                    Debug.Log("[GazeRI][GazeHandTest2] C no-effect: no held item.");
                    return;
                }

                int platformIndex =
                    GetCurrentGazeHandTest2PlatformIndexForPlace();

                if (!IsValidTest2PlatformDataIndex(platformIndex))
                {
                    ShowExperimentInfo("Look at a platform and use Okay.");

                    RecordTest2NoEffectInput(
                        "C",
                        Test2HeldItemIndex,
                        platformIndex,
                        "GazeHand Okay detected without valid platform gaze."
                    );

                    Debug.Log(
                        "[GazeRI][GazeHandTest2] C no-effect: current gaze is not on a valid platform. " +
                        "HeldItem=" + Test2HeldItemIndex +
                        ", LastOrigin=" + LastInputOriginWorld.ToString("F3") +
                        ", LastDirection=" + LastInputDirectionWorld.ToString("F3")
                    );

                    return;
                }

                Test2ActivatedPlatformIndex = platformIndex;

                Debug.Log(
                    "[GazeRI][GazeHandTest2] C execute. " +
                    "HeldItem=" + Test2HeldItemIndex +
                    ", Platform=" + platformIndex +
                    ", RequiredItem=" + Test2TargetIndexList[platformIndex]
                );

                ExecuteTest2PlaceFunction(
                    Test2TargetPlatformList[platformIndex]
                );

                ClearDwellTargetState(false);

                return;
            }

            GameObject targetObject = GazeHandActivatedObject;
            int itemIndex = GetTest2ItemIndex(targetObject);

            if (!IsValidTest2ItemDataIndex(itemIndex))
            {
                ShowExperimentInfo("No activated item.");

                RecordTest2NoEffectInput(
                    operationName,
                    -1,
                    -1,
                    "GazeHand gesture detected without activated item."
                );

                Debug.Log(
                    "[GazeRI][GazeHandTest2] " + operationName +
                    " no-effect: no activated item."
                );

                return;
            }

            ExecuteFunctionOption(
                operationName,
                targetObject
            );
        }
        finally
        {
            ClearDwellTargetState(false);

            if (operationName != "C")
            {
                Test2ActivatedPlatformIndex = -1;
            }

            ClearTest2GestureLogContext();
        }
    }

    private void RecordGazeHandInvalidNoActivatedTarget(string operationName)
    {
        RecordTest1NoEffectInput(
            operationName,
            "GazeHand gesture detected without activated target."
        );
    }

    public Material[] Color_List = new Material[9];
    /***********************************************************************************************************/
    /*****************************************Test 1 Env Functions**********************************************/
    /***********************************************************************************************************/
    public TMP_Text Test1Info;
    private bool Test1Build;
    private bool Test1Begin;
    private float BaseItemsSize = 5f;
    private float BaseItemsDistance = 5f;
    private Vector3 BaseItems_Background_Pos;
    private List<GameObject> BaseItems = null;
    private List<GameObject> BaseItems_Virtual_Clutch = null;
    private int BaseItemsHold = 5;
    private List<int> BaseHoldIndex = null;
    private int BaseItemHighlight = 5;
    private List<int> BaseHighlightIndex = null;
    private List<int> PendingHoldIndex = null;
    private List<int> ConfirmedIndex = null;

    private void Initial_Test1Scene()
    {
        BaseItems_Background_Pos = Vector3.zero;

        if (BaseItems != null)
        {
            if(BaseItems.Count != 0)
            {
                for(int i = 0; i < BaseItems.Count; i++)
                {
                    Destroy(BaseItems[i]);
                }
            }

            BaseItems.Clear();
        }

        if(BaseItems_Virtual_Clutch != null)
        {
            if(BaseItems_Virtual_Clutch.Count != 0)
            {
                for(int i = 0; i < BaseItems_Virtual_Clutch.Count; i++)
                {
                    Destroy(BaseItems_Virtual_Clutch[i]);
                }
            }

            BaseItems_Virtual_Clutch.Clear();
        }

        if(BaseHoldIndex != null)
        {
            BaseHoldIndex.Clear();
        }

        if(BaseHighlightIndex != null)
        {
            BaseHighlightIndex.Clear();
        }
        if(PendingHoldIndex != null)
        {
            PendingHoldIndex.Clear();
        }
        if(ConfirmedIndex != null)
        {
            ConfirmedIndex.Clear();
        }

        ClearExperimentTargetState();
        Clear_Function_Option_Menu_Immediate();
        ClearEyeShadowState();
    }

    private void Build_Test1Scene()
    {
        Initial_Test1Scene();
        BaseItems = new List<GameObject>();
        BaseItems_Virtual_Clutch = new List<GameObject>();
        BaseHoldIndex = new List<int>();
        BaseHighlightIndex = new List<int>();
        PendingHoldIndex = new List<int>();
        ConfirmedIndex = new List<int>();

        Vector3 C_pos = Camera.main.transform.position;

        float Scale = MathF.Tan(BaseItemsSize / 2f * Mathf.Deg2Rad) * BaseItemsDistance * 2f;
        BaseItems_Background_Pos = new Vector3(C_pos.x, C_pos.y, C_pos.z + BaseItemsDistance);

        Vector3 Begin_Pos = new Vector3(BaseItems_Background_Pos.x, BaseItems_Background_Pos.y - 4f * Scale, BaseItems_Background_Pos.z);
        for (int i = 0; i < 5; i++)
        {
            Vector3 Begin_Pos_V = new Vector3(Begin_Pos.x - 4f * Scale, Begin_Pos.y, Begin_Pos.z);
            for (int j = 0; j < 5; j++)
            {
                float x = Begin_Pos_V.x + UnityEngine.Random.Range(-0.4f * Scale, 0.4f * Scale);
                float y = Begin_Pos_V.y + UnityEngine.Random.Range(-0.4f * Scale, 0.4f * Scale);

                Build_Test1_Item(new Vector3(x, y, Begin_Pos_V.z), Scale);

                Begin_Pos_V.x += 2f * Scale;
            }
            Begin_Pos.y += 2f * Scale;
        }

        Set_Test1_Hold();
        Set_Test1_Highlight();
    }

    private void Build_Test1_Item(Vector3 Pos, float Scale)
    {
        GameObject Item = null;
        GameObject Virtual_Clutch = null;

        Item = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Item.name = "Sphere";
        Item.transform.localScale = new Vector3(Scale,Scale,Scale);

        Item.tag = "Dwell";
        Item.AddComponent<EyeTrackingArea>();
        Item.AddComponent<Angle_Distance>();
        Item.AddComponent<LineRenderer>();
        Item.GetComponent<LineRenderer>().positionCount = 0;

        GameObject Item_Mesh_Displayer = new GameObject();
        Item_Mesh_Displayer.name = Item.name + "_Mesh_Displayer";
        Item_Mesh_Displayer.transform.localScale = Item.transform.localScale;
        Item_Mesh_Displayer.AddComponent<MeshFilter>();
        Item_Mesh_Displayer.AddComponent<MeshRenderer>();
        Item_Mesh_Displayer.transform.position = Item.transform.position;
        Item_Mesh_Displayer.transform.parent = Item.transform;

        Item.GetComponent<Renderer>().material = Color_List[0];
        Item.transform.position = Pos;
        BaseItems.Add(Item);

        Virtual_Clutch = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Virtual_Clutch.name = "Virtual_Clutch_Sphere";
        Virtual_Clutch.transform.localScale = new Vector3(Scale, Scale, Scale);

        Virtual_Clutch.tag = "Dwell";
        Virtual_Clutch.AddComponent<EyeTrackingArea>();
        Virtual_Clutch.AddComponent<Angle_Distance>();
        Virtual_Clutch.AddComponent<LineRenderer>();
        Virtual_Clutch.GetComponent<LineRenderer>().positionCount = 0;
        Material material2 = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse"));
        material2.color = Color_List[0].color;
        Virtual_Clutch.GetComponent<Renderer>().material = material2;
        Virtual_Clutch.transform.position = Pos;
        BaseItems_Virtual_Clutch.Add(Virtual_Clutch);
        Virtual_Clutch.SetActive(false);
    }

    private void Set_Test1_Hold()
    {
        if (BaseHoldIndex == null)
        {
            BaseHoldIndex = new List<int>();
        }
        else
        {
            BaseHoldIndex.Clear();
        }

        for (int i = 0; i < BaseItems.Count; i += 5)
        {
            int num = UnityEngine.Random.Range(0, 5);
            int index = i + num;

            BaseHoldIndex.Add(index);

            BaseItems[index].GetComponent<Renderer>().material = Color_List[1];

            Material material2 = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse"));
            material2.color = Color_List[1].color;
            BaseItems_Virtual_Clutch[index].GetComponent<Renderer>().material = material2;
        }
    }

    private void Set_Test1_Highlight()
    {
        if (BaseHighlightIndex == null)
        {
            BaseHighlightIndex = new List<int>();
        }
        else
        {
            BaseHighlightIndex.Clear();
        }

        for (int i = 0; i < BaseItems.Count; i += 5)
        {
            int index;

            do
            {
                int num = UnityEngine.Random.Range(0, 5);
                index = i + num;
            }
            while (BaseHoldIndex != null && BaseHoldIndex.Contains(index));

            BaseHighlightIndex.Add(index);

            BaseItems[index].GetComponent<Renderer>().material = Color_List[2];

            Material material2 = new Material(Shader.Find("Legacy Shaders/Transparent/Diffuse"));
            material2.color = Color_List[2].color;
            BaseItems_Virtual_Clutch[index].GetComponent<Renderer>().material = material2;
        }
    }

    private void Clean_Test1_Scene()
    {
        Initial_Test1Scene();
        Test1Build = false;
        Test1Begin = false;
    }

    public void OnButtonClick_Build_Test1_Scene()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Scene locked.");
            return;
        }

        if (Test1Build)
        {
            if (Test1Info != null)
            {
                Test1Info.text = "Test1 already built.";
            }

            return;
        }

        if (Test2Build)
        {
            Clean_Test2_Scene();
        }

        Build_Test1Scene();

        Test1Build = true;
        Test1Begin = false;

        if (Test1Info != null)
        {
            Test1Info.text = "Test1 Built.";
        }
    }

    private void EnsureDefaultTestScene()
    {
        if (!Test1Build && !Test2Build)
        {
            Build_Test1Scene();

            Test1Build = true;
            Test1Begin = false;
        }
    }

    /***********************************************************************************************************/
    /*****************************************Test 2 Env Functions**********************************************/
    /***********************************************************************************************************/
    public TMP_Text Test2Info;
    private bool Test2Build;
    private bool Test2Begin;
    private float Test2ItemsSize = 5f;
    private float Test2ItemsDistance = 15f;
    private Vector3 Test2Background_Pos;
    private List<GameObject> Test2Items = null;
    private List<GameObject> Test2Items_Virtual_Clutch = null;
    private List<float> Test2ItemsScaleRecord = null;
    private List<int> Test2TargetIndexList = null;
    private List<GameObject> Test2TargetPlatformList = null;
    private List<GameObject> Test2TargetTextList = null;
    public Transform ObjectPreviewAnchor;

    private List<int> Test2ItemShapeIndexList = null;
    private List<int> Test2ItemColorVariantList = null;
    private List<Vector3> Test2ItemOriginalPositionList = null;

    private List<int> Test2PlatformPlacedItemIndexList = null;
    private List<bool> Test2PlatformFinishedList = null;

    private int Test2HeldItemIndex = -1;
    private GameObject Test2HeldPreviewObject = null;

    private int Test2ActivatedPlatformIndex = -1;

    private string[] Test2ObjectOptionNames = { "+", "-", "P" };
    private string[] Test2PlacedObjectOptionNames = { "+", "-" };
    private string[] Test2PlaceOptionNames = { "C" };

    private float Test2DwellSelectTimeLength = 0.6f;
    private float Test2PreviewForwardDistance = 0.5f;

    // Preview copy: use 5 degrees at 1m.
    private float Test2PreviewDisplayDistance = 1.0f;

    // Placed object on platform: use 5 degrees at 5m when scale record = 1.
    private float Test2PlacedItemDisplayDistance = 5.0f;

    // Platform layout: larger 八字形.
    // Inner platforms are farther forward.
    // Outer platforms are more lateral and slightly closer.
    private float Test2PlatformInnerForwardDistance = 6.8f;
    private float Test2PlatformOuterForwardDistance = 4.2f;

    private float Test2PlatformDownDistance = 2.0f;
    private float Test2PlatformInnerSideDistance = 7.0f;
    private float Test2PlatformOuterSideDistance = 10.0f;

    private float Test2PlatformYawAngle = 28f;

    private int Test2ItemsCount = 12;
    private int Test2TargetCount = 4;

    // Test2 placed item EyeShadow VC:
    // Only used when an item has already been placed on a platform.
    private float Test2PlacedEyeShadowVCOffsetAngle = 25f;
    private float Test2PlacedEyeShadowVC_MinOffset = 0.45f;

    private float Test2DefaultShapeAngularSize = 5f;
    private float Test2TallShapeAngularSize = 4f;

    private struct Test2ItemInfo
    {
        public int shapeIndex;
        public int colorVariant;
        public float scaleFactor;

        public Test2ItemInfo(int shapeIndex, int colorVariant, float scaleFactor)
        {
            this.shapeIndex = shapeIndex;
            this.colorVariant = colorVariant;
            this.scaleFactor = scaleFactor;
        }
    }

    private void Initial_Test2Scene()
    {
        Test2Background_Pos = Vector3.zero;

        if(Test2Items != null)
        {
            if(Test2Items.Count != 0)
            {
                for(int i = 0; i < Test2Items.Count; i++)
                {
                    Destroy(Test2Items[i]);
                }
            }

            Test2Items.Clear();
        }

        if(Test2Items_Virtual_Clutch != null)
        {
            if(Test2Items_Virtual_Clutch.Count != 0)
            {
                for(int i = 0; i < Test2Items_Virtual_Clutch.Count; i++)
                {
                    Destroy(Test2Items_Virtual_Clutch[i]);
                }                
            }

            Test2Items_Virtual_Clutch.Clear();
        }

        if(Test2ItemsScaleRecord != null)
        {
            Test2ItemsScaleRecord.Clear();
        }

        if (Test2TargetPlatformList != null)
        {
            for (int i = 0; i < Test2TargetPlatformList.Count; i++)
            {
                if (Test2TargetPlatformList[i] != null)
                {
                    Destroy(Test2TargetPlatformList[i]);
                }
            }

            Test2TargetPlatformList.Clear();
        }

        if (Test2TargetTextList != null)
        {
            for (int i = 0; i < Test2TargetTextList.Count; i++)
            {
                if (Test2TargetTextList[i] != null)
                {
                    Destroy(Test2TargetTextList[i]);
                }
            }

            Test2TargetTextList.Clear();
        }

        if (Test2TargetIndexList != null)
        {
            Test2TargetIndexList.Clear();
        }

        if (Test2ItemShapeIndexList != null)
        {
            Test2ItemShapeIndexList.Clear();
        }

        if (Test2ItemColorVariantList != null)
        {
            Test2ItemColorVariantList.Clear();
        }

        if (Test2ItemOriginalPositionList != null)
        {
            Test2ItemOriginalPositionList.Clear();
        }

        if (Test2PlatformPlacedItemIndexList != null)
        {
            Test2PlatformPlacedItemIndexList.Clear();
        }

        if (Test2PlatformFinishedList != null)
        {
            Test2PlatformFinishedList.Clear();
        }

        if (Test2HeldPreviewObject != null)
        {
            Destroy(Test2HeldPreviewObject);
            Test2HeldPreviewObject = null;
        }

        Test2HeldItemIndex = -1;
        Test2ActivatedPlatformIndex = -1;

        ClearExperimentTargetState();
        Clear_Function_Option_Menu_Immediate();
        ClearEyeShadowState();
    }

    private void Build_Test2Scene()
    {
        Initial_Test2Scene();
        Test2Items = new List<GameObject>();
        Test2Items_Virtual_Clutch = new List<GameObject>();
        Test2ItemsScaleRecord = new List<float>();

        Test2TargetIndexList = new List<int>();
        Test2TargetPlatformList = new List<GameObject>();
        Test2TargetTextList = new List<GameObject>();
        Test2ItemShapeIndexList = new List<int>();
        Test2ItemColorVariantList = new List<int>();
        Test2ItemOriginalPositionList = new List<Vector3>();

        Test2PlatformPlacedItemIndexList = new List<int>();
        Test2PlatformFinishedList = new List<bool>();

        Test2HeldItemIndex = -1;
        Test2ActivatedPlatformIndex = -1;
        Test2HeldPreviewObject = null;

        Vector3 C_pos = Camera.main.transform.position;

        float Scale = MathF.Tan(Test2ItemsSize / 2f * Mathf.Deg2Rad) * Test2ItemsDistance * 2f;
        Test2Background_Pos = new Vector3(C_pos.x, C_pos.y, C_pos.z + Test2ItemsDistance);

        List<Test2ItemInfo> infoList = CreateTest2ItemInfoList();
        int itemIndex = 0;

        float Spacing = 5f * Scale;
        Vector3 Begin_Pos = new Vector3(Test2Background_Pos.x, Test2Background_Pos.y - 1.5f * Spacing, Test2Background_Pos.z);

        for (int i = 0; i < 4; i++)
        {
            Vector3 Begin_Pos_V = new Vector3(Begin_Pos.x - 1.5f * Spacing, Begin_Pos.y, Begin_Pos.z);

            for (int j = 0; j < 4; j++)
            {
                if (itemIndex >= infoList.Count)
                    break;

                Test2ItemInfo info = infoList[itemIndex];
                Build_Test2_Item(Begin_Pos_V, info.shapeIndex, info.colorVariant, info.scaleFactor);

                Begin_Pos_V.x += Spacing;
                itemIndex++;
            }

            Begin_Pos.y += Spacing;
        }

        Set_Test2_Target(infoList);
    }

    private List<Test2ItemInfo> CreateTest2ItemInfoList()
    {
        List<Test2ItemInfo> infoList = new List<Test2ItemInfo>();

        for (int shapeIndex = 0; shapeIndex < 4; shapeIndex++)
        {
            for (int colorVariant = 0; colorVariant < 4; colorVariant++)
            {
                float scaleFactor;

                if (UnityEngine.Random.Range(0, 2) == 0)
                {
                    scaleFactor = 0.5f;
                }
                else
                {
                    scaleFactor = 2.0f;
                }

                infoList.Add(new Test2ItemInfo(shapeIndex, colorVariant, scaleFactor));
            }
        }

        ShuffleTest2ItemInfoList(infoList);

        return infoList;
    }

    private void ShuffleTest2ItemInfoList(List<Test2ItemInfo> list)
    {
        if (list == null)
            return;

        for (int i = 0; i < list.Count; i++)
        {
            int randomIndex = UnityEngine.Random.Range(i, list.Count);

            Test2ItemInfo temp = list[i];
            list[i] = list[randomIndex];
            list[randomIndex] = temp;
        }
    }

    private void Build_Test2_Item(
    Vector3 Pos,
    int ShapeIndex,
    int ColorIndex,
    float ScaleRecord)
    {
        int safeShapeIndex = Mathf.Clamp(ShapeIndex, 0, 3);

        float safeScaleRecord =
            Mathf.Clamp(ScaleRecord, 0.5f, 2.0f);

        safeScaleRecord =
            Mathf.Round(safeScaleRecord * 10f) / 10f;

        float shapeAngularSize = Test2DefaultShapeAngularSize;

        if (safeShapeIndex == 2 || safeShapeIndex == 3)
        {
            shapeAngularSize = Test2TallShapeAngularSize;
        }

        float changedScale =
            MathF.Tan(shapeAngularSize * safeScaleRecord / 2f * Mathf.Deg2Rad)
            * Test2ItemsDistance * 2f;

        PrimitiveType primitiveType = PrimitiveType.Sphere;
        string shapeName = "Sphere";

        if (safeShapeIndex == 0)
        {
            primitiveType = PrimitiveType.Sphere;
            shapeName = "Sphere";
        }
        else if (safeShapeIndex == 1)
        {
            primitiveType = PrimitiveType.Cube;
            shapeName = "Cube";
        }
        else if (safeShapeIndex == 2)
        {
            primitiveType = PrimitiveType.Capsule;
            shapeName = "Capsule";
        }
        else
        {
            primitiveType = PrimitiveType.Cylinder;
            shapeName = "Cylinder";
        }

        GameObject item =
            GameObject.CreatePrimitive(primitiveType);

        GameObject virtualClutch =
            GameObject.CreatePrimitive(primitiveType);

        if (item == null || virtualClutch == null)
        {
            if (item != null)
            {
                Destroy(item);
            }

            if (virtualClutch != null)
            {
                Destroy(virtualClutch);
            }

            Debug.LogError("[GazeRI][Test2Build] Failed to create Test2 item or virtual clutch.");
            return;
        }

        item.name = shapeName;
        item.transform.position = Pos;
        item.transform.localScale =
            new Vector3(changedScale, changedScale, changedScale);

        item.tag = "Dwell";
        item.AddComponent<EyeTrackingArea>();
        item.AddComponent<Angle_Distance>();

        LineRenderer itemLine = item.AddComponent<LineRenderer>();
        itemLine.positionCount = 0;

        Material itemMaterial;

        if (TryGetTest2ColorMaterial(ColorIndex, out itemMaterial))
        {
            Renderer itemRenderer = item.GetComponent<Renderer>();

            if (itemRenderer != null)
            {
                itemRenderer.material = itemMaterial;
            }
        }

        GameObject itemMeshDisplayer = new GameObject();
        itemMeshDisplayer.name = item.name + "_Mesh_Displayer";
        itemMeshDisplayer.transform.SetParent(item.transform);
        itemMeshDisplayer.transform.localPosition = Vector3.zero;
        itemMeshDisplayer.transform.localRotation = Quaternion.identity;
        itemMeshDisplayer.transform.localScale = Vector3.one;
        itemMeshDisplayer.AddComponent<MeshFilter>();
        itemMeshDisplayer.AddComponent<MeshRenderer>();

        virtualClutch.name = "Virtual_Clutch_" + shapeName;
        virtualClutch.transform.position = Pos;
        virtualClutch.transform.localScale =
            new Vector3(changedScale, changedScale, changedScale);

        virtualClutch.tag = "Dwell";
        virtualClutch.AddComponent<EyeTrackingArea>();
        virtualClutch.AddComponent<Angle_Distance>();

        LineRenderer virtualLine = virtualClutch.AddComponent<LineRenderer>();
        virtualLine.positionCount = 0;

        Shader transparentShader =
            Shader.Find("Legacy Shaders/Transparent/Diffuse");

        if (transparentShader != null)
        {
            Material virtualMaterial =
                new Material(transparentShader);

            virtualMaterial.color =
                GetTest2SafeColor(ColorIndex);

            Renderer virtualRenderer =
                virtualClutch.GetComponent<Renderer>();

            if (virtualRenderer != null)
            {
                virtualRenderer.material = virtualMaterial;
            }
        }

        virtualClutch.SetActive(false);

        // 所有 Test2 item 相关 list 必须在最后一起 Add。
        // 这样它们的 index 才一定同步。
        Test2Items.Add(item);
        Test2Items_Virtual_Clutch.Add(virtualClutch);
        Test2ItemsScaleRecord.Add(safeScaleRecord);
        Test2ItemShapeIndexList.Add(safeShapeIndex);
        Test2ItemColorVariantList.Add(ColorIndex);
        Test2ItemOriginalPositionList.Add(Pos);
    }

    private void Set_Test2_Target(List<Test2ItemInfo> infoList)
    {
        if (infoList == null || infoList.Count == 0)
            return;

        if (Test2TargetIndexList == null)
            Test2TargetIndexList = new List<int>();
        else
            Test2TargetIndexList.Clear();

        if (Test2TargetPlatformList == null)
            Test2TargetPlatformList = new List<GameObject>();
        else
            Test2TargetPlatformList.Clear();

        if (Test2TargetTextList == null)
            Test2TargetTextList = new List<GameObject>();
        else
            Test2TargetTextList.Clear();

        if (Test2PlatformPlacedItemIndexList == null)
            Test2PlatformPlacedItemIndexList = new List<int>();
        else
            Test2PlatformPlacedItemIndexList.Clear();

        if (Test2PlatformFinishedList == null)
            Test2PlatformFinishedList = new List<bool>();
        else
            Test2PlatformFinishedList.Clear();

        if (Test2Items == null ||
            Test2ItemsScaleRecord == null ||
            Test2ItemShapeIndexList == null ||
            Test2ItemColorVariantList == null)
            return;

        int count = Test2Items.Count;
        count = Mathf.Min(count, Test2ItemsScaleRecord.Count);
        count = Mathf.Min(count, Test2ItemShapeIndexList.Count);
        count = Mathf.Min(count, Test2ItemColorVariantList.Count);
        count = Mathf.Min(count, infoList.Count);

        if (count <= 0)
            return;

        List<int> candidateIndexList = new List<int>();

        for (int i = 0; i < count; i++)
        {
            if (IsValidTest2ItemDataIndex(i))
            {
                candidateIndexList.Add(i);
            }
        }

        ShuffleIntList(candidateIndexList);

        for (int i = 0; i < candidateIndexList.Count; i++)
        {
            if (Test2TargetIndexList.Count >= Test2TargetCount)
                break;

            int targetIndex = candidateIndexList[i];

            if (!IsValidTest2ItemDataIndex(targetIndex))
                continue;

            int shapeIndex = Test2ItemShapeIndexList[targetIndex];
            int colorVariant = Test2ItemColorVariantList[targetIndex];

            string targetText =
                GetTest2ColorName(colorVariant) + " " +
                GetTest2ShapeName(shapeIndex);

            int platformIndex = Test2TargetIndexList.Count;

            int platformCountBefore = Test2TargetPlatformList.Count;
            int textCountBefore = Test2TargetTextList.Count;

            Build_Test2_Target_Platform(
                platformIndex,
                targetText,
                colorVariant
            );

            bool platformCreated =
                Test2TargetPlatformList.Count == platformCountBefore + 1 &&
                Test2TargetTextList.Count == textCountBefore + 1;

            if (!platformCreated)
            {
                Debug.LogError(
                    "[GazeRI][Test2Build] Platform creation failed. " +
                    "Target index was not registered."
                );

                break;
            }

            Test2TargetIndexList.Add(targetIndex);
            Test2PlatformPlacedItemIndexList.Add(-1);
            Test2PlatformFinishedList.Add(false);

            UpdateTest2PlatformText(platformIndex);
        }

        LogTest2DataCounts("After Set_Test2_Target");
    }

    private void Build_Test2_Target_Platform(
    int platformIndex,
    string targetText,
    int colorVariant)
    {
        Camera mainCamera = Camera.main;

        if (mainCamera == null)
            return;

        Vector3 cameraPos = mainCamera.transform.position;

        // Keep using world direction, not current head-facing direction.
        Vector3 forward = Vector3.forward;
        Vector3 right = Vector3.right;

        float sideDistance = Test2PlatformInnerSideDistance;
        float forwardDistance = Test2PlatformInnerForwardDistance;

        if (platformIndex == 0 || platformIndex == 3)
        {
            sideDistance = Test2PlatformOuterSideDistance;
            forwardDistance = Test2PlatformOuterForwardDistance;
        }

        float sideSign = 1f;

        if (platformIndex == 0 || platformIndex == 1)
        {
            sideSign = -1f;
        }

        Vector3 platformPos =
            new Vector3(
                cameraPos.x,
                cameraPos.y - Test2PlatformDownDistance,
                cameraPos.z
            ) +
            forward * forwardDistance +
            right * sideSign * sideDistance;

        GameObject platform = GameObject.CreatePrimitive(PrimitiveType.Cube);
        platform.name = "Test2_Target_Platform_" + platformIndex;
        platform.transform.position = platformPos;
        platform.transform.localScale = new Vector3(1f, 0.2f, 1f);

        // Slight visual yaw for 八字 layout.
        platform.transform.rotation =
            Quaternion.Euler(
                0f,
                sideSign * Test2PlatformYawAngle,
                0f
            );

        platform.AddComponent<EyeTrackingArea>();
        platform.AddComponent<Angle_Distance>();

        if (Color_List != null &&
            Color_List.Length > 4 &&
            Color_List[4] != null)
        {
            platform.GetComponent<Renderer>().material = Color_List[4];
        }

        Test2TargetPlatformList.Add(platform);

        float textForwardOffset = 0.55f;
        float textHeightOffset = 0.30f;
        float textScale = 0.22f;
        float textTiltAngle = 25f;

        Vector3 toUser =
            Vector3.ProjectOnPlane(
                cameraPos - platformPos,
                Vector3.up
            );

        if (toUser.sqrMagnitude < 0.0001f)
        {
            toUser = -forward;
        }

        toUser.Normalize();

        Vector3 textPos =
            platformPos +
            Vector3.up * textHeightOffset +
            toUser * textForwardOffset;

        GameObject textObject =
            new GameObject("Test2_Target_Text_" + platformIndex);

        textObject.transform.position = textPos;

        TextMeshPro tmp = textObject.AddComponent<TextMeshPro>();
        tmp.text = targetText;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.fontSize = 5.8f;
        tmp.fontStyle = FontStyles.Bold;
        tmp.enableWordWrapping = true;
        tmp.color = GetTest2TargetTextColor(colorVariant);

        tmp.outlineColor = Color.black;
        tmp.outlineWidth = 0.18f;

        tmp.rectTransform.sizeDelta = new Vector2(4.5f, 1.2f);

        textObject.transform.localScale = Vector3.one * textScale;

        // TextMeshPro front/back correction.
        // If text was reversed before, this 180f is the key fix.
        textObject.transform.rotation =
            Quaternion.LookRotation(toUser, Vector3.up) *
            Quaternion.Euler(textTiltAngle, 180f, 0f);

        Test2TargetTextList.Add(textObject);
    }

    private Color GetTest2TargetTextColor(int colorVariant)
    {
        if (Color_List != null &&
            colorVariant >= 0 &&
            colorVariant < Color_List.Length &&
            Color_List[colorVariant] != null)
        {
            Color baseColor = Color_List[colorVariant].color;

            float h;
            float s;
            float v;

            Color.RGBToHSV(baseColor, out h, out s, out v);

            s = Mathf.Clamp01(Mathf.Max(s, 0.75f));
            v = Mathf.Clamp01(Mathf.Max(v, 0.95f));

            Color result = Color.HSVToRGB(h, s, v);
            result.a = 1f;

            return result;
        }

        return Color.white;
    }

    private void ShuffleIntList(List<int> list)
    {
        if (list == null)
            return;

        for (int i = 0; i < list.Count; i++)
        {
            int randomIndex = UnityEngine.Random.Range(i, list.Count);

            int temp = list[i];
            list[i] = list[randomIndex];
            list[randomIndex] = temp;
        }
    }

    private string GetTest2ColorName(int colorVariant)
    {
        if (colorVariant == 0)
            return "White";

        if (colorVariant == 1)
            return "Indigo";

        if (colorVariant == 2)
            return "Yellow";

        if (colorVariant == 3)
            return "Green";

        return "UnknownColor";
    }

    private string GetTest2ShapeName(int shapeIndex)
    {
        if (shapeIndex == 0)
            return "Sphere";

        if (shapeIndex == 1)
            return "Cube";

        if (shapeIndex == 2)
            return "Capsule";

        if (shapeIndex == 3)
            return "Cylinder";

        return "UnknownShape";
    }

    private void Clean_Test2_Scene()
    {
        Initial_Test2Scene();
        Test2Build = false;
        Test2Begin = false;
    }

    public void OnButtonClick_Build_Test2_Scene()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Scene locked.");
            return;
        }

        if (Test2Build)
        {
            if (Test2Info != null)
            {
                Test2Info.text = "Test2 already built.";
            }

            return;
        }

        if (Test1Build)
        {
            Clean_Test1_Scene();
        }

        Build_Test2Scene();

        Test2Build = true;
        Test2Begin = false;

        if (Test2Info != null)
        {
            Test2Info.text = "Test2 Built.";
        }
    }

    /***********************************************************************************************************/
    /*****************************************Test 1 Data Collection********************************************/
    /***********************************************************************************************************/
    private System.DateTime Test1StartTime;
    private System.DateTime Test1EndTime;
    private double Test1CompletionTime = 0.0;

    private int Test1TotalOperationCount = 0;
    private int Test1ErrorOperationCount = 0;
    private int Test1NoEffectInputCount = 0;

    private int Test1HOperationCount = 0;
    private int Test1SOperationCount = 0;
    private int Test1COperationCount = 0;

    private int Test1TargetActivationCount = 0;
    private int Test1FunctionMenuOpenCount = 0;
    private int Test1FunctionMenuTimeoutCount = 0;

    private float Test1HandMovementDistance = 0f;
    private Vector3 LastHandPosition;
    private bool HasLastHandPosition = false;

    private List<string> Test1OperationEventLog = new List<string>();

    private void UpdateTest1FrameData()
    {
        if (!Test1Begin)
            return;

        if (HandTransform == null)
            return;

        if (HasLastHandPosition)
        {
            Test1HandMovementDistance += Vector3.Distance(LastHandPosition, HandTransform.position);
        }

        LastHandPosition = HandTransform.position;
        HasLastHandPosition = true;
    }

    public void OnButtonClick_Begin_Test1()
    {
        if (IsExperimentLocked())
        {
            if (Test1Info != null)
            {
                Test1Info.text = "Experiment locked.";
            }

            return;
        }

        if (!Test1Build || Test2Build)
        {
            if (Test1Info != null)
            {
                Test1Info.text = "Build Test1 first.";
            }

            return;
        }

        StartCoroutine(Begin_Test1_AfterDelay());
    }

    private IEnumerator Begin_Test1_AfterDelay()
    {
        ExperimentPreparing = true;

        float countdownSeconds = 3f;
        float beginTime = Time.unscaledTime;

        while (true)
        {
            float elapsed = Time.unscaledTime - beginTime;
            float remaining = countdownSeconds - elapsed;

            if (remaining <= 0f)
            {
                break;
            }

            if (Test1Info != null)
            {
                Test1Info.text = "Test1 starts in " + remaining.ToString("F2") + "s.";
            }

            yield return null;
        }

        if (Test1Info != null)
        {
            Test1Info.text = "Test1 starts in 0.00s.";
        }

        if (!Test1Build || Test2Build)
        {
            ExperimentPreparing = false;

            if (Test1Info != null)
            {
                Test1Info.text = "Test1 start failed.";
            }

            yield break;
        }

        ClearDwellTargetState();
        ClearEyeShadowState();

        Build_Test1Scene();

        Test1Build = true;
        Test2Build = false;

        InitializeTest1ExperimentData();

        Test1Begin = true;
        Test2Begin = false;

        ExperimentPreparing = false;

        if (Test1Info != null)
        {
            Test1Info.text = "Test1 Started.";
        }
    }

    private void InitializeTest1ExperimentData()
    {
        Test1StartTime = System.DateTime.Now;
        Test1EndTime = Test1StartTime;
        Test1CompletionTime = 0.0;

        Test1TotalOperationCount = 0;
        Test1ErrorOperationCount = 0;
        Test1NoEffectInputCount = 0;

        Test1HOperationCount = 0;
        Test1SOperationCount = 0;
        Test1COperationCount = 0;

        Test1TargetActivationCount = 0;
        Test1FunctionMenuOpenCount = 0;
        Test1FunctionMenuTimeoutCount = 0;

        Test1HandMovementDistance = 0f;
        HasLastHandPosition = false;

        if (Test1OperationEventLog == null)
        {
            Test1OperationEventLog = new List<string>();
        }
        else
        {
            Test1OperationEventLog.Clear();
        }

        ClearTest1GestureLogContext();

        Test1OperationEventLog.Add(
            "ElapsedTime/实验已用时间(s)," +
            "Technique/技术," +
            "TriggerType/触发方式," +
            "InputHand/输入手," +
            "HandRole/手部角色," +
            "GestureName/手势名称," +
            "Operation/操作," +
            "TargetIndex/目标编号," +
            "TargetStateBefore/操作前状态," +
            "TargetStateAfter/操作后状态," +
            "IsError/是否错误," +
            "ErrorType/错误类型"
        );
    }

    private void RecordTest1OperationEvent(
        string operationName,
        int targetIndex,
        string stateBefore,
        string stateAfter,
        bool isError,
        string errorType)
    {
        if (!Test1Begin)
            return;

        Test1TotalOperationCount++;

        if (operationName == "H")
        {
            Test1HOperationCount++;
        }
        else if (operationName == "S")
        {
            Test1SOperationCount++;
        }
        else if (operationName == "C")
        {
            Test1COperationCount++;
        }

        if (isError)
        {
            Test1ErrorOperationCount++;
        }

        double elapsed = GET_SUB_SECONDS(Test1StartTime, System.DateTime.Now);

        string line =
            elapsed.ToString("F3") + "," +
            GetCurrentTechniqueName() + "," +
            GetCurrentTriggerTypeName() + "," +
            Test1CurrentInputHandForLog + "," +
            Test1CurrentHandRoleForLog + "," +
            Test1CurrentGestureNameForLog + "," +
            operationName + "," +
            targetIndex + "," +
            stateBefore + "," +
            stateAfter + "," +
            isError + "," +
            errorType;

        Test1OperationEventLog.Add(line);
    }

    private void SetTest1GestureLogContext(
    string inputHand,
    string handRole,
    string gestureName)
    {
        Test1CurrentInputHandForLog = FormatInputHandForLog(inputHand);
        Test1CurrentHandRoleForLog = FormatHandRoleForLog(handRole);
        Test1CurrentGestureNameForLog = FormatGestureNameForLog(gestureName);
    }

    private void ClearTest1GestureLogContext()
    {
        Test1CurrentInputHandForLog = "None/无";
        Test1CurrentHandRoleForLog = "None/无";
        Test1CurrentGestureNameForLog = "None/无";
    }

    private string FormatInputHandForLog(string handSide)
    {
        if (handSide == "Left")
            return "Left/左手";

        if (handSide == "Right")
            return "Right/右手";

        if (handSide == "IMU")
            return "IMU/惯性输入";

        if (string.IsNullOrEmpty(handSide))
            return "None/无";

        return handSide;
    }

    private string FormatHandRoleForLog(string handRole)
    {
        if (handRole == "DominantHand")
            return "DominantHand/主用手";

        if (handRole == "ControlHand")
            return "ControlHand/控制系统手";

        if (string.IsNullOrEmpty(handRole))
            return "None/无";

        return handRole;
    }

    private string FormatGestureNameForLog(string gestureName)
    {
        if (string.IsNullOrEmpty(gestureName))
            return "UnknownGesture/未知手势";

        return gestureName;
    }

    private string GetCurrentTriggerTypeName()
    {
        if (GazeDwell || EyeShadow)
        {
            return "VirtualButton/虚拟按键";
        }

        if (GazeIMU)
        {
            return "IMUGesture/IMU手势";
        }

        if (GazeHand)
        {
            return "HandGesture/手势";
        }

        return "None/无";
    }

    private string GetTest1TargetStateName(int index)
    {
        if (BaseHighlightIndex != null && BaseHighlightIndex.Contains(index))
        {
            return "Highlight/待H目标";
        }

        if (BaseHoldIndex != null && BaseHoldIndex.Contains(index))
        {
            return "Hold/待S目标";
        }

        if (PendingHoldIndex != null && PendingHoldIndex.Contains(index))
        {
            return "PendingHold/待C目标";
        }

        if (ConfirmedIndex != null && ConfirmedIndex.Contains(index))
        {
            return "Confirmed/已确认";
        }

        return "Normal/普通目标";
    }

    /***********************************************************************************************************/
    /*****************************************Test 2 Data Collection********************************************/
    /***********************************************************************************************************/
    private System.DateTime Test2StartTime;
    private System.DateTime Test2EndTime;
    private double Test2CompletionTime = 0.0;

    private int Test2TotalOperationCount = 0;
    private int Test2ErrorOperationCount = 0;
    private int Test2NoEffectInputCount = 0;

    private int Test2PlusOperationCount = 0;
    private int Test2MinusOperationCount = 0;
    private int Test2POperationCount = 0;
    private int Test2COperationCount = 0;

    private int Test2WrongScaleDirectionCount = 0;
    private int Test2BoundaryScaleCount = 0;
    private int Test2RedundantScaleCount = 0;
    private int Test2NonTargetScaleCount = 0;
    private int Test2WrongPCount = 0;
    private int Test2WrongCCount = 0;

    private int Test2ItemActivationCount = 0;
    private int Test2PlatformActivationCount = 0;
    private int Test2FunctionMenuOpenCount = 0;
    private int Test2FunctionMenuTimeoutCount = 0;
    private int Test2VirtualClutchActivationCount = 0;
    private int Test2VirtualClutchTimeoutCount = 0;

    private float Test2HandMovementDistance = 0f;
    private Vector3 LastTest2HandPosition;
    private bool HasLastTest2HandPosition = false;

    private string Test2CurrentInputHandForLog = "None/无";
    private string Test2CurrentHandRoleForLog = "None/无";
    private string Test2CurrentGestureNameForLog = "None/无";

    private List<string> Test2EventLog = new List<string>();

    public void OnButtonClick_Begin_Test2()
    {
        if (IsExperimentLocked())
        {
            if (Test2Info != null)
            {
                Test2Info.text = "Experiment locked.";
            }

            return;
        }

        if (!Test2Build || Test1Build)
        {
            if (Test2Info != null)
            {
                Test2Info.text = "Build Test2 first.";
            }

            return;
        }

        StartCoroutine(Begin_Test2_AfterDelay());
    }

    private IEnumerator Begin_Test2_AfterDelay()
    {
        ExperimentPreparing = true;

        float countdownSeconds = 3f;
        float beginTime = Time.unscaledTime;

        while (true)
        {
            float elapsed = Time.unscaledTime - beginTime;
            float remaining = countdownSeconds - elapsed;

            if (remaining <= 0f)
            {
                break;
            }

            if (Test2Info != null)
            {
                Test2Info.text = "Test2 starts in " + remaining.ToString("F2") + "s.";
            }

            yield return null;
        }

        if (Test2Info != null)
        {
            Test2Info.text = "Test2 starts in 0.00s.";
        }

        if (!Test2Build || Test1Build)
        {
            ExperimentPreparing = false;

            if (Test2Info != null)
            {
                Test2Info.text = "Test2 start failed.";
            }

            yield break;
        }

        ClearDwellTargetState();
        ClearEyeShadowState();

        Build_Test2Scene();

        Test1Build = false;
        Test2Build = true;

        Test1Begin = false;
        Test2Begin = true;

        InitializeTest2ExperimentData();

        ExperimentPreparing = false;

        if (Test2Info != null)
        {
            Test2Info.text = "Test2 Started.";
        }
    }

    private void InitializeTest2ExperimentData()
    {
        Test2StartTime = System.DateTime.Now;
        Test2EndTime = Test2StartTime;
        Test2CompletionTime = 0.0;

        Test2TotalOperationCount = 0;
        Test2ErrorOperationCount = 0;
        Test2NoEffectInputCount = 0;

        Test2PlusOperationCount = 0;
        Test2MinusOperationCount = 0;
        Test2POperationCount = 0;
        Test2COperationCount = 0;

        Test2WrongScaleDirectionCount = 0;
        Test2BoundaryScaleCount = 0;
        Test2RedundantScaleCount = 0;
        Test2NonTargetScaleCount = 0;
        Test2WrongPCount = 0;
        Test2WrongCCount = 0;

        Test2ItemActivationCount = 0;
        Test2PlatformActivationCount = 0;
        Test2FunctionMenuOpenCount = 0;
        Test2FunctionMenuTimeoutCount = 0;
        Test2VirtualClutchActivationCount = 0;
        Test2VirtualClutchTimeoutCount = 0;

        Test2HandMovementDistance = 0f;
        HasLastTest2HandPosition = false;

        if (Test2EventLog == null)
        {
            Test2EventLog = new List<string>();
        }
        else
        {
            Test2EventLog.Clear();
        }

        ClearTest2GestureLogContext();

        Test2EventLog.Add(
            "ElapsedTime/实验已用时间(s)," +
            "EventType/事件类型," +
            "Technique/技术," +
            "TriggerType/触发方式," +
            "InputHand/输入手," +
            "HandRole/手部角色," +
            "GestureName/手势名称," +
            "Operation/操作," +
            "ItemIndex/物体编号," +
            "PlatformIndex/台子编号," +
            "RequiredItemIndex/台子要求物体编号," +
            "StateBefore/操作前状态," +
            "StateAfter/操作后状态," +
            "ScaleBefore/操作前Scale," +
            "ScaleAfter/操作后Scale," +
            "IsError/是否错误," +
            "ErrorType/错误类型," +
            "Note/备注"
        );

        RecordTest2ProcessEvent(
            "ExperimentStart",
            "",
            -1,
            -1,
            "Test2 started."
        );
    }

    private void UpdateTest2FrameData()
    {
        if (!Test2Begin)
            return;

        Transform movementAnchor = GetCurrentTest2MovementAnchor();

        if (movementAnchor == null)
            return;

        if (HasLastTest2HandPosition)
        {
            Test2HandMovementDistance +=
                Vector3.Distance(
                    LastTest2HandPosition,
                    movementAnchor.position
                );
        }

        LastTest2HandPosition = movementAnchor.position;
        HasLastTest2HandPosition = true;
    }

    private Transform GetCurrentTest2MovementAnchor()
    {
        if (GazeIMU)
        {
            if (HandTransform != null)
            {
                return HandTransform;
            }

            return ObjectPreviewAnchor;
        }

        if (ObjectPreviewAnchor != null)
        {
            return ObjectPreviewAnchor;
        }

        return HandTransform;
    }

    private void SetTest2GestureLogContext(
        string inputHand,
        string handRole,
        string gestureName)
    {
        Test2CurrentInputHandForLog = FormatInputHandForLog(inputHand);
        Test2CurrentHandRoleForLog = FormatHandRoleForLog(handRole);
        Test2CurrentGestureNameForLog = FormatGestureNameForLog(gestureName);
    }

    private void ClearTest2GestureLogContext()
    {
        Test2CurrentInputHandForLog = "None/无";
        Test2CurrentHandRoleForLog = "None/无";
        Test2CurrentGestureNameForLog = "None/无";
    }

    private string ToCsv(string value)
    {
        if (value == null)
        {
            value = "";
        }

        value = value.Replace("\"", "\"\"");

        return "\"" + value + "\"";
    }

    private string GetTest2ScaleText(int itemIndex)
    {
        if (!IsValidTest2ScaleRecordIndex(itemIndex))
            return "NA";

        return Test2ItemsScaleRecord[itemIndex].ToString("F2");
    }

    private float GetTest2ScaleValue(int itemIndex)
    {
        if (!IsValidTest2ScaleRecordIndex(itemIndex))
            return -1f;

        return Test2ItemsScaleRecord[itemIndex];
    }

    private bool IsTest2TaskTargetItem(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return false;

        if (Test2TargetIndexList == null)
            return false;

        return Test2TargetIndexList.Contains(itemIndex);
    }

    private int GetTest2PlatformIndexByRequiredItem(int itemIndex)
    {
        if (Test2TargetIndexList == null)
            return -1;

        for (int i = 0; i < Test2TargetIndexList.Count; i++)
        {
            if (Test2TargetIndexList[i] == itemIndex)
                return i;
        }

        return -1;
    }

    private int GetTest2RequiredItemIndexForPlatform(int platformIndex)
    {
        if (Test2TargetIndexList == null)
            return -1;

        if (platformIndex < 0 ||
            platformIndex >= Test2TargetIndexList.Count)
            return -1;

        return Test2TargetIndexList[platformIndex];
    }

    private string GetTest2ItemDescription(int itemIndex)
    {
        if (!IsValidTest2ItemDataIndex(itemIndex))
            return "InvalidItem/无效物体";

        return
            GetTest2ColorName(Test2ItemColorVariantList[itemIndex]) + " " +
            GetTest2ShapeName(Test2ItemShapeIndexList[itemIndex]) +
            " Scale=" + GetTest2ScaleText(itemIndex);
    }

    private string GetTest2ItemStateName(int itemIndex)
    {
        if (!IsValidTest2ItemIndex(itemIndex))
            return "Invalid/无效";

        if (IsTest2ItemFinished(itemIndex))
            return "Finished/已完成";

        int placedPlatformIndex =
            GetTest2PlatformIndexByPlacedItem(itemIndex);

        if (placedPlatformIndex >= 0)
        {
            int requiredIndex =
                GetTest2RequiredItemIndexForPlatform(placedPlatformIndex);

            if (requiredIndex == itemIndex)
                return "PlacedCorrectPlatform/已放到正确台子";

            return "PlacedWrongPlatform/已放到错误台子";
        }

        if (Test2HeldItemIndex == itemIndex)
            return "Held/持有中";

        if (IsTest2TaskTargetItem(itemIndex))
            return "TaskTarget/任务目标";

        return "NonTarget/非任务目标";
    }

    private void RecordTest2ProcessEvent(
        string eventType,
        string operationName,
        int itemIndex,
        int platformIndex,
        string note)
    {
        if (!Test2Begin)
            return;

        if (eventType == "NoEffectInput")
        {
            Test2NoEffectInputCount++;
        }
        else if (eventType == "ItemActivation")
        {
            Test2ItemActivationCount++;
        }
        else if (eventType == "PlatformActivation")
        {
            Test2PlatformActivationCount++;
        }
        else if (eventType == "FunctionMenuOpen")
        {
            Test2FunctionMenuOpenCount++;
        }
        else if (eventType == "FunctionMenuTimeout")
        {
            Test2FunctionMenuTimeoutCount++;
        }
        else if (eventType == "VirtualClutchActivated")
        {
            Test2VirtualClutchActivationCount++;
        }
        else if (eventType == "VirtualClutchTimeout")
        {
            Test2VirtualClutchTimeoutCount++;
        }

        AppendTest2EventLog(
            eventType,
            operationName,
            itemIndex,
            platformIndex,
            "",
            "",
            "NA",
            "NA",
            false,
            "None/无",
            note
        );
    }

    private void RecordTest2NoEffectInput(
        string operationName,
        int itemIndex,
        int platformIndex,
        string note)
    {
        RecordTest2ProcessEvent(
            "NoEffectInput",
            operationName,
            itemIndex,
            platformIndex,
            note
        );
    }

    private void RecordTest2TaskOperationEvent(
        string operationName,
        int itemIndex,
        int platformIndex,
        string stateBefore,
        string stateAfter,
        float scaleBefore,
        float scaleAfter,
        bool isError,
        string errorType,
        string note)
    {
        if (!Test2Begin)
            return;

        Test2TotalOperationCount++;

        if (operationName == "+")
        {
            Test2PlusOperationCount++;
        }
        else if (operationName == "-")
        {
            Test2MinusOperationCount++;
        }
        else if (operationName == "P")
        {
            Test2POperationCount++;
        }
        else if (operationName == "C")
        {
            Test2COperationCount++;
        }

        if (isError)
        {
            Test2ErrorOperationCount++;

            if (errorType == "WrongScaleDirection/缩放方向错误")
            {
                Test2WrongScaleDirectionCount++;
            }
            else if (errorType == "BoundaryScale/边界缩放")
            {
                Test2BoundaryScaleCount++;
            }
            else if (errorType == "RedundantScale/多余缩放")
            {
                Test2RedundantScaleCount++;
            }
            else if (errorType == "NonTargetScale/非目标缩放")
            {
                Test2NonTargetScaleCount++;
            }
            else if (errorType == "WrongP/错误P")
            {
                Test2WrongPCount++;
            }
            else if (errorType == "WrongC/错误C")
            {
                Test2WrongCCount++;
            }
        }

        AppendTest2EventLog(
            "TaskOperation",
            operationName,
            itemIndex,
            platformIndex,
            stateBefore,
            stateAfter,
            scaleBefore.ToString("F2"),
            scaleAfter.ToString("F2"),
            isError,
            errorType,
            note
        );
    }

    private void AppendTest2EventLog(
        string eventType,
        string operationName,
        int itemIndex,
        int platformIndex,
        string stateBefore,
        string stateAfter,
        string scaleBefore,
        string scaleAfter,
        bool isError,
        string errorType,
        string note)
    {
        if (Test2EventLog == null)
        {
            Test2EventLog = new List<string>();
        }

        double elapsed = 0.0;

        if (Test2Begin)
        {
            elapsed = GET_SUB_SECONDS(
                Test2StartTime,
                System.DateTime.Now
            );
        }

        int requiredItemIndex =
            GetTest2RequiredItemIndexForPlatform(platformIndex);

        string line =
            elapsed.ToString("F3") + "," +
            ToCsv(eventType) + "," +
            ToCsv(GetCurrentTechniqueName()) + "," +
            ToCsv(GetCurrentTriggerTypeName()) + "," +
            ToCsv(Test2CurrentInputHandForLog) + "," +
            ToCsv(Test2CurrentHandRoleForLog) + "," +
            ToCsv(Test2CurrentGestureNameForLog) + "," +
            ToCsv(operationName) + "," +
            itemIndex + "," +
            platformIndex + "," +
            requiredItemIndex + "," +
            ToCsv(stateBefore) + "," +
            ToCsv(stateAfter) + "," +
            ToCsv(scaleBefore) + "," +
            ToCsv(scaleAfter) + "," +
            isError + "," +
            ToCsv(errorType) + "," +
            ToCsv(note);

        Test2EventLog.Add(line);
    }

    private bool IsTest2ScaleOperationError(
        int itemIndex,
        bool scaleUp,
        float scaleBefore,
        out string errorType)
    {
        errorType = "None/无";

        if (!IsTest2TaskTargetItem(itemIndex))
        {
            errorType = "NonTargetScale/非目标缩放";
            return true;
        }

        if (scaleUp && scaleBefore >= 2.0f - 0.01f)
        {
            errorType = "BoundaryScale/边界缩放";
            return true;
        }

        if (!scaleUp && scaleBefore <= 0.5f + 0.01f)
        {
            errorType = "BoundaryScale/边界缩放";
            return true;
        }

        if (Mathf.Abs(scaleBefore - 1.0f) < 0.01f)
        {
            errorType = "RedundantScale/多余缩放";
            return true;
        }

        if (scaleBefore < 1.0f && !scaleUp)
        {
            errorType = "WrongScaleDirection/缩放方向错误";
            return true;
        }

        if (scaleBefore > 1.0f && scaleUp)
        {
            errorType = "WrongScaleDirection/缩放方向错误";
            return true;
        }

        return false;
    }

    private void CheckTest2Finished()
    {
        if (!Test2Begin)
            return;

        if (Test2TargetIndexList == null ||
            Test2PlatformPlacedItemIndexList == null ||
            Test2PlatformFinishedList == null)
            return;

        if (Test2TargetIndexList.Count == 0)
            return;

        for (int i = 0; i < Test2TargetIndexList.Count; i++)
        {
            if (!IsValidTest2PlatformDataIndex(i))
                return;

            int requiredIndex = Test2TargetIndexList[i];
            int placedIndex = Test2PlatformPlacedItemIndexList[i];

            if (placedIndex != requiredIndex)
                return;

            if (!IsValidTest2ScaleRecordIndex(placedIndex))
                return;

            if (Mathf.Abs(Test2ItemsScaleRecord[placedIndex] - 1.0f) >= 0.01f)
                return;

            if (i >= Test2PlatformFinishedList.Count ||
                !Test2PlatformFinishedList[i])
                return;
        }

        FinishTest2Experiment();
    }

    private void FinishTest2Experiment()
    {
        if (!Test2Begin)
            return;

        Test2EndTime = System.DateTime.Now;
        Test2CompletionTime =
            GET_SUB_SECONDS(Test2StartTime, Test2EndTime);

        ClearTest2GestureLogContext();

        RecordTest2ProcessEvent(
            "ExperimentFinished",
            "",
            -1,
            -1,
            "All required items are on correct platforms with scale 1.00."
        );

        WriteTest2ResultFile();
        WriteTest2LogFile();

        Test2Begin = false;

        ClearDwellTargetState();
        ClearEyeShadowState();
        ClearTest2HeldPreview();

        if (Test2Info != null)
        {
            Test2Info.text = "Test2 Finished.";
        }

        Debug.Log("[GazeRI][Test2] Finished. Time = " + Test2CompletionTime);
    }

    private void WriteTest2ResultFile()
    {
        try
        {
            string resultPath =
                GetExperimentFilePath("Test2", "Result");

            using (StreamWriter sw =
                new StreamWriter(resultPath, true, Encoding.UTF8, 1024))
            {
                sw.AutoFlush = true;

                sw.WriteLine("=== Test2 Result Start ===");
                sw.WriteLine("DateTime/记录时间: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sw.WriteLine("Technique/技术: " + GetCurrentTechniqueName());
                sw.WriteLine("Scene/场景: Test2");
                sw.WriteLine("CompletionTime/完成时间(s): " + Test2CompletionTime.ToString("F3"));

                sw.WriteLine("MinimumTaskOperation/理论最少任务操作数: 28");
                sw.WriteLine("TotalOperation/总操作数: " + Test2TotalOperationCount);
                sw.WriteLine("ErrorOperation/错误操作数: " + Test2ErrorOperationCount);
                sw.WriteLine("NoEffectInput/无效输入数: " + Test2NoEffectInputCount);

                sw.WriteLine("PlusOperation/+操作数: " + Test2PlusOperationCount);
                sw.WriteLine("MinusOperation/-操作数: " + Test2MinusOperationCount);
                sw.WriteLine("POperation/P操作数: " + Test2POperationCount);
                sw.WriteLine("COperation/C操作数: " + Test2COperationCount);

                sw.WriteLine("WrongScaleDirection/缩放方向错误数: " + Test2WrongScaleDirectionCount);
                sw.WriteLine("BoundaryScale/边界缩放错误数: " + Test2BoundaryScaleCount);
                sw.WriteLine("RedundantScale/多余缩放错误数: " + Test2RedundantScaleCount);
                sw.WriteLine("NonTargetScale/非目标缩放错误数: " + Test2NonTargetScaleCount);
                sw.WriteLine("WrongP/错误P数: " + Test2WrongPCount);
                sw.WriteLine("WrongC/错误C数: " + Test2WrongCCount);

                sw.WriteLine("ItemActivation/物体激活数: " + Test2ItemActivationCount);
                sw.WriteLine("PlatformActivation/台子激活数: " + Test2PlatformActivationCount);
                sw.WriteLine("FunctionMenuOpen/功能菜单出现次数: " + Test2FunctionMenuOpenCount);
                sw.WriteLine("FunctionMenuTimeout/功能菜单超时次数: " + Test2FunctionMenuTimeoutCount);
                sw.WriteLine("VirtualClutchActivation/虚拟离合激活数: " + Test2VirtualClutchActivationCount);
                sw.WriteLine("VirtualClutchTimeout/虚拟离合超时数: " + Test2VirtualClutchTimeoutCount);

                sw.WriteLine("HandMovementDistance/手部移动距离: " + Test2HandMovementDistance.ToString("F3"));
                sw.WriteLine("StartTime/开始时间: " + Test2StartTime.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sw.WriteLine("EndTime/结束时间: " + Test2EndTime.ToString("yyyy-MM-dd HH:mm:ss.fff"));

                if (Test2TargetIndexList != null)
                {
                    for (int i = 0; i < Test2TargetIndexList.Count; i++)
                    {
                        int requiredIndex = Test2TargetIndexList[i];
                        int placedIndex = -1;

                        if (Test2PlatformPlacedItemIndexList != null &&
                            i >= 0 &&
                            i < Test2PlatformPlacedItemIndexList.Count)
                        {
                            placedIndex = Test2PlatformPlacedItemIndexList[i];
                        }

                        sw.WriteLine(
                            "Platform " + i +
                            " Required=" + requiredIndex +
                            " Placed=" + placedIndex +
                            " RequiredDesc=" + GetTest2ItemDescription(requiredIndex) +
                            " PlacedDesc=" + GetTest2ItemDescription(placedIndex)
                        );
                    }
                }

                sw.WriteLine("=== Test2 Result End ===");
                sw.WriteLine();
            }

            Debug.Log("[GazeRI][Test2] Result saved: " + resultPath);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[GazeRI][Test2] Result save failed: " + e.Message);
        }
    }

    private void WriteTest2LogFile()
    {
        try
        {
            string logPath =
                GetExperimentFilePath("Test2", "Log");

            using (StreamWriter sw =
                new StreamWriter(logPath, true, Encoding.UTF8, 1024))
            {
                sw.AutoFlush = true;

                sw.WriteLine("=== Test2 Log Start ===");
                sw.WriteLine("DateTime/记录时间: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sw.WriteLine("Technique/技术: " + GetCurrentTechniqueName());
                sw.WriteLine("Scene/场景: Test2");

                if (Test2EventLog != null)
                {
                    for (int i = 0; i < Test2EventLog.Count; i++)
                    {
                        sw.WriteLine(Test2EventLog[i]);
                    }
                }

                sw.WriteLine("=== Test2 Log End ===");
                sw.WriteLine();
            }

            Debug.Log("[GazeRI][Test2] Log saved: " + logPath);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[GazeRI][Test2] Log save failed: " + e.Message);
        }
    }

    /***********************************************************************************************************/
    /*****************************************Experiment Data Collection****************************************/
    /***********************************************************************************************************/
    private string GetCurrentTechniqueFileName()
    {
        if (GazeDwell)
            return "Dwell";

        if (EyeShadow)
            return "EyeShadow";

        if (GazeIMU)
            return "GazeIMU";

        if (GazeHand)
            return "GazeHand";

        return "None";
    }

    private string GetExperimentFilePath(string sceneName, string fileType)
    {
        string fileName = GetCurrentTechniqueFileName() + "_" + sceneName + "_" + fileType + ".txt";

        return Path.Combine(Application.persistentDataPath, fileName);
    }

    private void WriteTest1ResultFile()
    {
        try
        {
            string resultPath = GetExperimentFilePath("Test1", "Result");

            using (StreamWriter sw = new StreamWriter(resultPath, true, Encoding.UTF8, 1024))
            {
                sw.AutoFlush = true;

                sw.WriteLine("=== Test1 Result Start ===");
                sw.WriteLine("DateTime/记录时间: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sw.WriteLine("Technique/技术: " + GetCurrentTechniqueName());
                sw.WriteLine("Scene/场景: Test1");
                sw.WriteLine("CompletionTime/完成时间(s): " + Test1CompletionTime.ToString("F3"));
                sw.WriteLine("TotalOperation/总操作数: " + Test1TotalOperationCount);
                sw.WriteLine("ErrorOperation/错误操作数: " + Test1ErrorOperationCount);
                sw.WriteLine("NoEffectInput/无效输入数: " + Test1NoEffectInputCount);
                sw.WriteLine("HOperation/H操作数: " + Test1HOperationCount);
                sw.WriteLine("SOperation/S操作数: " + Test1SOperationCount);
                sw.WriteLine("COperation/C操作数: " + Test1COperationCount);
                sw.WriteLine("TargetActivation/目标激活数: " + Test1TargetActivationCount);
                sw.WriteLine("FunctionMenuOpen/功能菜单出现次数: " + Test1FunctionMenuOpenCount);
                sw.WriteLine("FunctionMenuTimeout/功能菜单超时次数: " + Test1FunctionMenuTimeoutCount);
                sw.WriteLine("HandMovementDistance/手部移动距离: " + Test1HandMovementDistance.ToString("F3"));
                sw.WriteLine("StartTime/开始时间: " + Test1StartTime.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sw.WriteLine("EndTime/结束时间: " + Test1EndTime.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sw.WriteLine("=== Test1 Result End ===");
                sw.WriteLine();
            }

            Debug.Log("[GazeRI][Test1] Result saved: " + resultPath);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[GazeRI][Test1] Result save failed: " + e.Message);
        }
    }

    private void WriteTest1LogFile()
    {
        try
        {
            string logPath = GetExperimentFilePath("Test1", "Log");

            using (StreamWriter sw = new StreamWriter(logPath, true, Encoding.UTF8, 1024))
            {
                sw.AutoFlush = true;

                sw.WriteLine("=== Test1 Log Start ===");
                sw.WriteLine("DateTime/记录时间: " + System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sw.WriteLine("Technique/技术: " + GetCurrentTechniqueName());
                sw.WriteLine("Scene/场景: Test1");

                if (Test1OperationEventLog != null)
                {
                    for (int i = 0; i < Test1OperationEventLog.Count; i++)
                    {
                        sw.WriteLine(Test1OperationEventLog[i]);
                    }
                }

                sw.WriteLine("=== Test1 Log End ===");
                sw.WriteLine();
            }

            Debug.Log("[GazeRI][Test1] Log saved: " + logPath);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[GazeRI][Test1] Log save failed: " + e.Message);
        }
    }

    private void Clean_Current_Test_Scene()
    {
        ClearDwellTargetState();

        if (Test1Build)
        {
            Clean_Test1_Scene();
        }

        if (Test2Build)
        {
            Clean_Test2_Scene();
        }

        Test1Begin = false;
        Test2Begin = false;
    }

    public void OnButtonClick_Return_Previous_Scene()
    {
        if (IsExperimentLocked())
        {
            ShowExperimentInfo("Experiment locked.");
            return;
        }

        Clean_Current_Test_Scene();

        GazeDwell = false;
        GazeIMU = false;
        GazeHand = false;
        EyeShadow = false;

        if (dwellRing != null)
        {
            dwellRing.DeactivateDwell();
        }

        SceneManager.LoadScene("SampleScene");
    }
}
