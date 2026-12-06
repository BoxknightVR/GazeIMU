using System;
using System.Reflection;
using UnityEngine;
using Unity.XR.PXR;

public class PicoCustomHandGestureDetector : MonoBehaviour
{
    [Header("Receiver")]
    public MonoBehaviour signalReceiver;

    [Header("Hand Selection")]
    public bool detectLeftHand = true;
    public bool detectRightHand = true;

    [Header("Hand Role")]
    public bool rightHandIsDominantHand = true;

    [Header("Gesture Selection")]
    public bool detectFirst = true;
    public bool detectSecond = true;
    public bool detectFour = true;
    public bool detectThumbUp = true;
    public bool detectOkay = true;

    // =========================
    // Temporal parameters
    // Dominant hand is used for task operations.
    // Control hand is used for system control, so it needs a longer hold time.
    // =========================
    private const float DOMINANT_HAND_STABLE_HOLD_TIME = 0.60f;
    private const float CONTROL_HAND_STABLE_HOLD_TIME = 5.00f;

    private const float COOLDOWN_TIME = 0.80f;
    private const float MISMATCH_RELEASE_TIME = 0.25f;
    private const float ACTIVE_GESTURE_LOG_INTERVAL = 2.00f;
    private const float CONTROL_PROGRESS_UPDATE_INTERVAL = 0.05f;

    // =========================
    // Log control
    // =========================
    private const bool LOG_GESTURE_CANDIDATE = true;
    private const bool LOG_GESTURE_DETECTED = true;
    private const bool LOG_GESTURE_HOLD = true;
    private const bool LOG_GESTURE_RELEASED = true;

    // =========================
    // General finger thresholds
    // straightness close to 1 = extended
    // straightness close to 0.5 = bent
    // =========================
    private const float EXTENDED_ENTER = 0.92f;
    private const float EXTENDED_RELEASE = 0.86f;

    private const float BENT_ENTER = 0.70f;
    private const float BENT_RELEASE = 0.78f;

    private const float SECOND_EXTENDED_ENTER = 0.90f;
    private const float SECOND_EXTENDED_RELEASE = 0.84f;

    private const float SECOND_OTHER_BENT_ENTER = 0.82f;
    private const float SECOND_OTHER_BENT_RELEASE = 0.90f;

    // =========================
    // ThumbUp thresholds
    // ThumbUp is stricter now to avoid fist being recognized as ThumbUp.
    // =========================
    private const float THUMB_UP_THUMB_EXTENDED_ENTER = 0.92f;
    private const float THUMB_UP_THUMB_EXTENDED_RELEASE = 0.86f;

    private const float THUMB_UP_PALM_RATIO_ENTER = 2.15f;
    private const float THUMB_UP_PALM_RATIO_RELEASE = 1.95f;

    private const float THUMB_UP_MIN_TIP_DISTANCE_ENTER = 1.05f;
    private const float THUMB_UP_MIN_TIP_DISTANCE_RELEASE = 0.85f;

    // =========================
    // Four thresholds
    // Four = four fingers extended + thumb folded.
    // This is stricter now to avoid open palm being recognized as Four.
    // =========================
    private const float FOUR_THUMB_PALM_RATIO_ENTER = 1.65f;
    private const float FOUR_THUMB_PALM_RATIO_RELEASE = 1.95f;

    private const float FOUR_THUMB_INDEX_DISTANCE_ENTER = 1.80f;
    private const float FOUR_THUMB_INDEX_DISTANCE_RELEASE = 2.10f;

    // =========================
    // Okay thresholds
    // D_I = normalized distance between thumb tip and index tip.
    // =========================
    private const float OKAY_DISTANCE_ENTER = 0.42f;
    private const float OKAY_DISTANCE_RELEASE = 0.62f;

    private const float OKAY_INDEX_MAX_STRAIGHTNESS_ENTER = 0.92f;
    private const float OKAY_INDEX_MAX_STRAIGHTNESS_RELEASE = 0.97f;

    private const float OKAY_OTHER_FINGERS_EXTENDED_ENTER = 0.88f;
    private const float OKAY_OTHER_FINGERS_EXTENDED_RELEASE = 0.80f;

    private const float OKAY_OTHER_TIP_DISTANCE_MIN_ENTER = 0.75f;
    private const float OKAY_OTHER_TIP_DISTANCE_MIN_RELEASE = 0.60f;

    private HandJointLocations leftJointLocations;
    private HandJointLocations rightJointLocations;

    private HandRuntimeState leftState = new HandRuntimeState();
    private HandRuntimeState rightState = new HandRuntimeState();

    private enum CustomGestureType
    {
        None,
        First,
        Second,
        Four,
        ThumbUp,
        Okay
    }

    private class HandRuntimeState
    {
        public CustomGestureType candidateGesture = CustomGestureType.None;
        public CustomGestureType activeGesture = CustomGestureType.None;

        public float candidateSince = -1f;
        public float mismatchSince = -1f;
        public float lastSignalTime = -999f;
        public float nextActiveGestureLogTime = 0f;
        public float nextProgressReportTime = 0f;
    }

    private struct FingerMetrics
    {
        public bool valid;
        public float straightness;
        public float palmRatio;
    }

    private struct HandMetrics
    {
        public bool valid;

        public FingerMetrics thumb;
        public FingerMetrics index;
        public FingerMetrics middle;
        public FingerMetrics ring;
        public FingerMetrics little;

        public float thumbIndexDistanceNorm;
        public float thumbMiddleDistanceNorm;
        public float thumbRingDistanceNorm;
        public float thumbLittleDistanceNorm;
        public float thumbMinFingerDistanceNorm;
    }

    private void Awake()
    {
        EnsureJointArray(ref leftJointLocations);
        EnsureJointArray(ref rightJointLocations);

        if (signalReceiver == null)
        {
            Debug.LogWarning(
                "[GazeRI][CustomHandGesture] signalReceiver is not assigned. " +
                "Please assign HandSceneEyeTrackingManager or GazeIMUEyeTrackingManager in Inspector."
            );
        }
    }

    private void Update()
    {
        if (detectLeftHand)
        {
            UpdateHand(
                HandType.HandLeft,
                "Left",
                ref leftJointLocations,
                leftState
            );
        }
        else
        {
            CancelControlGestureProgressIfNeeded("Left", leftState);
            ResetHandState(leftState);
        }

        if (detectRightHand)
        {
            UpdateHand(
                HandType.HandRight,
                "Right",
                ref rightJointLocations,
                rightState
            );
        }
        else
        {
            CancelControlGestureProgressIfNeeded("Right", rightState);
            ResetHandState(rightState);
        }
    }

    private void CancelControlGestureProgressIfNeeded(
    string handName,
    HandRuntimeState state)
    {
        if (state == null)
            return;

        if (state.candidateGesture == CustomGestureType.None)
            return;

        string handRole = GetHandRoleName(handName);

        if (handRole != "ControlHand")
            return;

        float requiredStableHoldTime = GetRequiredStableHoldTime(handRole);

        SendGestureHoldProgress(
            handName,
            handRole,
            state.candidateGesture.ToString(),
            0f,
            requiredStableHoldTime,
            false
        );
    }

    private string GetHandRoleName(string handName)
    {
        bool isRightHand = handName == "Right";

        bool isDominant =
            rightHandIsDominantHand && isRightHand ||
            !rightHandIsDominantHand && !isRightHand;

        if (isDominant)
        {
            return "DominantHand";
        }

        return "ControlHand";
    }

    private float GetRequiredStableHoldTime(string handRole)
    {
        if (handRole == "ControlHand")
        {
            return CONTROL_HAND_STABLE_HOLD_TIME;
        }

        return DOMINANT_HAND_STABLE_HOLD_TIME;
    }

    private void UpdateHand(
    HandType handType,
    string handName,
    ref HandJointLocations jointLocations,
    HandRuntimeState state)
    {
        string handRole = GetHandRoleName(handName);
        float requiredStableHoldTime = GetRequiredStableHoldTime(handRole);

        if (!TryUpdateHandJoints(handType, ref jointLocations))
        {
            if (state.activeGesture != CustomGestureType.None && LOG_GESTURE_RELEASED)
            {
                Debug.Log(
                    "[GazeRI][CustomHandGesture] Released | " +
                    "Hand=" + handName +
                    ", Role=" + handRole +
                    ", Gesture=" + state.activeGesture +
                    ", Reason=TrackingLost" +
                    ", Time=" + Time.time.ToString("F2") +
                    ", Frame=" + Time.frameCount
                );
            }

            CancelControlGestureProgressIfNeeded(handName, state);
            ResetHandState(state);
            return;
        }

        HandMetrics metrics;

        if (!TryCalculateHandMetrics(ref jointLocations, out metrics))
        {
            CancelControlGestureProgressIfNeeded(handName, state);
            ResetHandState(state);
            return;
        }

        CustomGestureType matchedGesture = DetectGesture(metrics);

        UpdateGestureState(
            handName,
            handRole,
            matchedGesture,
            metrics,
            state,
            requiredStableHoldTime
        );
    }

    // ============================================================
    // Gesture priority:
    // Okay > ThumbUp > Four > Second > First
    // ============================================================

    private CustomGestureType DetectGesture(HandMetrics metrics)
    {
        if (!metrics.valid)
            return CustomGestureType.None;

        if (detectOkay && IsOkayEnter(metrics))
            return CustomGestureType.Okay;

        if (detectThumbUp && IsThumbUpEnter(metrics))
            return CustomGestureType.ThumbUp;

        if (detectFour && IsFourEnter(metrics))
            return CustomGestureType.Four;

        if (detectSecond && IsSecondEnter(metrics))
            return CustomGestureType.Second;

        if (detectFirst && IsFirstEnter(metrics))
            return CustomGestureType.First;

        return CustomGestureType.None;
    }

    private bool IsGestureHeld(CustomGestureType gesture, HandMetrics metrics)
    {
        if (!metrics.valid)
            return false;

        switch (gesture)
        {
            case CustomGestureType.First:
                return detectFirst && IsFirstHold(metrics);

            case CustomGestureType.Second:
                return detectSecond && IsSecondHold(metrics);

            case CustomGestureType.Four:
                return detectFour && IsFourHold(metrics);

            case CustomGestureType.ThumbUp:
                return detectThumbUp && IsThumbUpHold(metrics);

            case CustomGestureType.Okay:
                return detectOkay && IsOkayHold(metrics);

            default:
                return false;
        }
    }

    // ============================================================
    // First:
    // index extended
    // middle/ring/little bent
    // thumb ignored
    // ============================================================

    private bool IsFirstEnter(HandMetrics m)
    {
        return
            IsExtendedEnter(m.index) &&
            IsBentEnter(m.middle) &&
            IsBentEnter(m.ring) &&
            IsBentEnter(m.little);
    }

    private bool IsFirstHold(HandMetrics m)
    {
        return
            IsExtendedHold(m.index) &&
            IsBentHold(m.middle) &&
            IsBentHold(m.ring) &&
            IsBentHold(m.little);
    }

    // ============================================================
    // Second:
    // index + middle extended
    // other fingers ignored
    // ============================================================

    private bool IsSecondEnter(HandMetrics m)
    {
        return
            m.index.valid &&
            m.middle.valid &&
            m.index.straightness >= SECOND_EXTENDED_ENTER &&
            m.middle.straightness >= SECOND_EXTENDED_ENTER &&

            m.ring.valid &&
            m.little.valid &&
            m.ring.straightness <= SECOND_OTHER_BENT_ENTER &&
            m.little.straightness <= SECOND_OTHER_BENT_ENTER;
    }

    private bool IsSecondHold(HandMetrics m)
    {
        return
            m.index.valid &&
            m.middle.valid &&
            m.index.straightness >= SECOND_EXTENDED_RELEASE &&
            m.middle.straightness >= SECOND_EXTENDED_RELEASE &&

            m.ring.valid &&
            m.little.valid &&
            m.ring.straightness <= SECOND_OTHER_BENT_RELEASE &&
            m.little.straightness <= SECOND_OTHER_BENT_RELEASE;
    }

    // ============================================================
    // Four:
    // index/middle/ring/little extended
    // thumb folded close to palm
    // ============================================================

    private bool IsFourEnter(HandMetrics m)
    {
        return
            IsExtendedEnter(m.index) &&
            IsExtendedEnter(m.middle) &&
            IsExtendedEnter(m.ring) &&
            IsExtendedEnter(m.little) &&

            m.thumb.valid &&
            m.thumb.palmRatio <= FOUR_THUMB_PALM_RATIO_ENTER &&
            m.thumbIndexDistanceNorm <= FOUR_THUMB_INDEX_DISTANCE_ENTER;
    }

    private bool IsFourHold(HandMetrics m)
    {
        return
            IsExtendedHold(m.index) &&
            IsExtendedHold(m.middle) &&
            IsExtendedHold(m.ring) &&
            IsExtendedHold(m.little) &&

            m.thumb.valid &&
            m.thumb.palmRatio <= FOUR_THUMB_PALM_RATIO_RELEASE &&
            m.thumbIndexDistanceNorm <= FOUR_THUMB_INDEX_DISTANCE_RELEASE;
    }

    // ============================================================
    // ThumbUp:
    // thumb extended
    // index/middle/ring/little bent
    // thumb far enough away from other fingertips
    // ============================================================

    private bool IsThumbUpEnter(HandMetrics m)
    {
        return
            m.thumb.valid &&
            m.thumb.straightness >= THUMB_UP_THUMB_EXTENDED_ENTER &&
            m.thumb.palmRatio >= THUMB_UP_PALM_RATIO_ENTER &&
            m.thumbMinFingerDistanceNorm >= THUMB_UP_MIN_TIP_DISTANCE_ENTER &&

            IsBentEnter(m.index) &&
            IsBentEnter(m.middle) &&
            IsBentEnter(m.ring) &&
            IsBentEnter(m.little);
    }

    private bool IsThumbUpHold(HandMetrics m)
    {
        return
            m.thumb.valid &&
            m.thumb.straightness >= THUMB_UP_THUMB_EXTENDED_RELEASE &&
            m.thumb.palmRatio >= THUMB_UP_PALM_RATIO_RELEASE &&
            m.thumbMinFingerDistanceNorm >= THUMB_UP_MIN_TIP_DISTANCE_RELEASE &&

            IsBentHold(m.index) &&
            IsBentHold(m.middle) &&
            IsBentHold(m.ring) &&
            IsBentHold(m.little);
    }

    // ============================================================
    // Okay:
    // thumb tip and index tip close
    // middle/ring/little extended
    // ============================================================

    private bool IsOkayEnter(HandMetrics m)
    {
        return
            // thumb and index must be very close
            m.thumbIndexDistanceNorm <= OKAY_DISTANCE_ENTER &&

            // index should be curled, not fully extended
            m.index.valid &&
            m.index.straightness <= OKAY_INDEX_MAX_STRAIGHTNESS_ENTER &&

            // other three fingers should be clearly extended
            m.middle.valid &&
            m.ring.valid &&
            m.little.valid &&
            m.middle.straightness >= OKAY_OTHER_FINGERS_EXTENDED_ENTER &&
            m.ring.straightness >= OKAY_OTHER_FINGERS_EXTENDED_ENTER &&
            m.little.straightness >= OKAY_OTHER_FINGERS_EXTENDED_ENTER &&

            // thumb should not be close to other fingertips
            m.thumbMiddleDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_ENTER &&
            m.thumbRingDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_ENTER &&
            m.thumbLittleDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_ENTER;
    }

    private bool IsOkayHold(HandMetrics m)
    {
        return
            // holding is slightly looser than entering
            m.thumbIndexDistanceNorm <= OKAY_DISTANCE_RELEASE &&

            m.index.valid &&
            m.index.straightness <= OKAY_INDEX_MAX_STRAIGHTNESS_RELEASE &&

            m.middle.valid &&
            m.ring.valid &&
            m.little.valid &&
            m.middle.straightness >= OKAY_OTHER_FINGERS_EXTENDED_RELEASE &&
            m.ring.straightness >= OKAY_OTHER_FINGERS_EXTENDED_RELEASE &&
            m.little.straightness >= OKAY_OTHER_FINGERS_EXTENDED_RELEASE &&

            m.thumbMiddleDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_RELEASE &&
            m.thumbRingDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_RELEASE &&
            m.thumbLittleDistanceNorm >= OKAY_OTHER_TIP_DISTANCE_MIN_RELEASE;
    }

    // ============================================================
    // State machine
    // ============================================================

    private void UpdateGestureState(
    string handName,
    string handRole,
    CustomGestureType matchedGesture,
    HandMetrics metrics,
    HandRuntimeState state,
    float requiredStableHoldTime)
    {
        if (state.activeGesture != CustomGestureType.None)
        {
            bool stillHeld = IsGestureHeld(state.activeGesture, metrics);

            if (!stillHeld)
            {
                if (state.mismatchSince < 0f)
                {
                    state.mismatchSince = Time.time;
                }
            }
            else
            {
                state.mismatchSince = -1f;
            }

            bool shouldRelease =
                state.mismatchSince >= 0f &&
                Time.time - state.mismatchSince >= MISMATCH_RELEASE_TIME;

            if (shouldRelease)
            {
                CustomGestureType releasedGesture = state.activeGesture;

                state.activeGesture = CustomGestureType.None;
                state.candidateGesture = CustomGestureType.None;
                state.candidateSince = -1f;
                state.mismatchSince = -1f;
                state.nextProgressReportTime = 0f;

                if (LOG_GESTURE_RELEASED)
                {
                    Debug.Log(
                        "[GazeRI][CustomHandGesture] Released | " +
                        "Hand=" + handName +
                        ", Role=" + handRole +
                        ", Gesture=" + releasedGesture +
                        ", Reason=MismatchTimeout, " +
                        FormatHandMetrics(metrics) +
                        ", Time=" + Time.time.ToString("F2") +
                        ", Frame=" + Time.frameCount
                    );
                }

                return;
            }

            if (LOG_GESTURE_HOLD && Time.time >= state.nextActiveGestureLogTime)
            {
                state.nextActiveGestureLogTime =
                    Time.time + ACTIVE_GESTURE_LOG_INTERVAL;

                Debug.Log(
                    "[GazeRI][CustomHandGesture] Holding | " +
                    "Hand=" + handName +
                    ", Role=" + handRole +
                    ", Gesture=" + state.activeGesture +
                    ", " + FormatHandMetrics(metrics) +
                    ", Time=" + Time.time.ToString("F2") +
                    ", Frame=" + Time.frameCount
                );
            }

            return;
        }

        if (matchedGesture == CustomGestureType.None)
        {
            if (state.candidateGesture != CustomGestureType.None)
            {
                ReportControlGestureProgress(
                    handName,
                    handRole,
                    state.candidateGesture.ToString(),
                    0f,
                    requiredStableHoldTime,
                    false,
                    state
                );
            }

            state.candidateGesture = CustomGestureType.None;
            state.candidateSince = -1f;
            state.mismatchSince = -1f;
            state.nextProgressReportTime = 0f;
            return;
        }

        if (state.candidateGesture != matchedGesture)
        {
            if (state.candidateGesture != CustomGestureType.None)
            {
                ReportControlGestureProgress(
                    handName,
                    handRole,
                    state.candidateGesture.ToString(),
                    0f,
                    requiredStableHoldTime,
                    false,
                    state
                );
            }

            state.candidateGesture = matchedGesture;
            state.candidateSince = Time.time;
            state.mismatchSince = -1f;
            state.nextProgressReportTime = 0f;

            ReportControlGestureProgress(
                handName,
                handRole,
                matchedGesture.ToString(),
                0f,
                requiredStableHoldTime,
                true,
                state
            );

            if (LOG_GESTURE_CANDIDATE)
            {
                Debug.Log(
                    "[GazeRI][CustomHandGesture] Candidate | " +
                    "Hand=" + handName +
                    ", Role=" + handRole +
                    ", Gesture=" + matchedGesture +
                    ", " + FormatHandMetrics(metrics) +
                    ", NeedHold=" + requiredStableHoldTime.ToString("F2") + "s" +
                    ", Time=" + Time.time.ToString("F2") +
                    ", Frame=" + Time.frameCount
                );
            }

            return;
        }

        float candidateDuration = Time.time - state.candidateSince;

        ReportControlGestureProgress(
            handName,
            handRole,
            matchedGesture.ToString(),
            candidateDuration,
            requiredStableHoldTime,
            true,
            state
        );

        if (candidateDuration < requiredStableHoldTime)
            return;

        if (Time.time - state.lastSignalTime < COOLDOWN_TIME)
            return;

        state.activeGesture = matchedGesture;
        state.lastSignalTime = Time.time;
        state.mismatchSince = -1f;
        state.nextActiveGestureLogTime =
            Time.time + ACTIVE_GESTURE_LOG_INTERVAL;

        if (LOG_GESTURE_DETECTED)
        {
            Debug.Log(
                "[GazeRI][CustomHandGesture] Detected | " +
                "Hand=" + handName +
                ", Role=" + handRole +
                ", Gesture=" + matchedGesture +
                ", " + FormatHandMetrics(metrics) +
                ", HoldTime=" + candidateDuration.ToString("F2") + "s" +
                ", Time=" + Time.time.ToString("F2") +
                ", Frame=" + Time.frameCount
            );
        }

        SendGestureSignal(handName, handRole, matchedGesture.ToString());
    }

    // ============================================================
    // Metrics calculation
    // ============================================================

    private bool TryCalculateHandMetrics(
        ref HandJointLocations jointLocations,
        out HandMetrics metrics)
    {
        metrics = new HandMetrics();
        metrics.valid = false;

        metrics.thumb = CalculateFingerMetrics(
            ref jointLocations,
            HandJoint.JointThumbMetacarpal,
            HandJoint.JointThumbProximal,
            HandJoint.JointThumbDistal,
            HandJoint.JointThumbTip
        );

        metrics.index = CalculateFingerMetrics(
            ref jointLocations,
            HandJoint.JointIndexProximal,
            HandJoint.JointIndexIntermediate,
            HandJoint.JointIndexDistal,
            HandJoint.JointIndexTip
        );

        metrics.middle = CalculateFingerMetrics(
            ref jointLocations,
            HandJoint.JointMiddleProximal,
            HandJoint.JointMiddleIntermediate,
            HandJoint.JointMiddleDistal,
            HandJoint.JointMiddleTip
        );

        metrics.ring = CalculateFingerMetrics(
            ref jointLocations,
            HandJoint.JointRingProximal,
            HandJoint.JointRingIntermediate,
            HandJoint.JointRingDistal,
            HandJoint.JointRingTip
        );

        metrics.little = CalculateFingerMetrics(
            ref jointLocations,
            HandJoint.JointLittleProximal,
            HandJoint.JointLittleIntermediate,
            HandJoint.JointLittleDistal,
            HandJoint.JointLittleTip
        );

        if (!metrics.thumb.valid ||
            !metrics.index.valid ||
            !metrics.middle.valid ||
            !metrics.ring.valid ||
            !metrics.little.valid)
        {
            return false;
        }

        Vector3 palm;
        Vector3 indexProximal;

        Vector3 thumbTip;
        Vector3 indexTip;
        Vector3 middleTip;
        Vector3 ringTip;
        Vector3 littleTip;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointPalm, out palm))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointIndexProximal, out indexProximal))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointThumbTip, out thumbTip))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointIndexTip, out indexTip))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointMiddleTip, out middleTip))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointRingTip, out ringTip))
            return false;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointLittleTip, out littleTip))
            return false;

        float normBase = Vector3.Distance(palm, indexProximal);

        if (normBase <= 0.0001f)
            return false;

        metrics.thumbIndexDistanceNorm =
            Vector3.Distance(thumbTip, indexTip) / normBase;

        metrics.thumbMiddleDistanceNorm =
            Vector3.Distance(thumbTip, middleTip) / normBase;

        metrics.thumbRingDistanceNorm =
            Vector3.Distance(thumbTip, ringTip) / normBase;

        metrics.thumbLittleDistanceNorm =
            Vector3.Distance(thumbTip, littleTip) / normBase;

        float minA = Mathf.Min(
            metrics.thumbIndexDistanceNorm,
            metrics.thumbMiddleDistanceNorm
        );

        float minB = Mathf.Min(
            metrics.thumbRingDistanceNorm,
            metrics.thumbLittleDistanceNorm
        );

        metrics.thumbMinFingerDistanceNorm = Mathf.Min(minA, minB);

        metrics.valid = true;
        return true;
    }

    private FingerMetrics CalculateFingerMetrics(
        ref HandJointLocations jointLocations,
        HandJoint proximalJoint,
        HandJoint intermediateJoint,
        HandJoint distalJoint,
        HandJoint tipJoint)
    {
        FingerMetrics result = new FingerMetrics();
        result.valid = false;
        result.straightness = 0f;
        result.palmRatio = 999f;

        Vector3 palm;
        Vector3 proximal;
        Vector3 intermediate;
        Vector3 distal;
        Vector3 tip;

        if (!TryGetJointPosition(ref jointLocations, HandJoint.JointPalm, out palm))
            return result;

        if (!TryGetJointPosition(ref jointLocations, proximalJoint, out proximal))
            return result;

        if (!TryGetJointPosition(ref jointLocations, intermediateJoint, out intermediate))
            return result;

        if (!TryGetJointPosition(ref jointLocations, distalJoint, out distal))
            return result;

        if (!TryGetJointPosition(ref jointLocations, tipJoint, out tip))
            return result;

        float segmentLength =
            Vector3.Distance(proximal, intermediate) +
            Vector3.Distance(intermediate, distal) +
            Vector3.Distance(distal, tip);

        if (segmentLength <= 0.0001f)
            return result;

        result.straightness =
            Vector3.Distance(proximal, tip) / segmentLength;

        float palmToProximal = Vector3.Distance(palm, proximal);

        if (palmToProximal > 0.0001f)
        {
            result.palmRatio =
                Vector3.Distance(palm, tip) / palmToProximal;
        }

        result.valid = true;
        return result;
    }

    // ============================================================
    // PICO joint access
    // ============================================================

    private bool TryUpdateHandJoints(
        HandType handType,
        ref HandJointLocations jointLocations)
    {
        EnsureJointArray(ref jointLocations);

        bool success = PXR_HandTracking.GetJointLocations(
            handType,
            ref jointLocations
        );

        if (!success)
            return false;

        if (jointLocations.isActive == 0)
            return false;

        if (jointLocations.jointLocations == null)
            return false;

        return true;
    }

    private void EnsureJointArray(ref HandJointLocations jointLocations)
    {
        int jointCount = (int)HandJoint.JointMax;

        if (jointLocations.jointLocations == null ||
            jointLocations.jointLocations.Length < jointCount)
        {
            jointLocations.jointLocations = new HandJointLocation[jointCount];
        }
    }

    private bool TryGetJointPosition(
        ref HandJointLocations jointLocations,
        HandJoint joint,
        out Vector3 position)
    {
        position = Vector3.zero;

        int index = (int)joint;

        if (jointLocations.jointLocations == null)
            return false;

        if (index < 0 || index >= jointLocations.jointLocations.Length)
            return false;

        HandJointLocation location = jointLocations.jointLocations[index];

        bool positionValid =
            (location.locationStatus & HandLocationStatus.PositionValid) != 0;

        bool positionTracked =
            (location.locationStatus & HandLocationStatus.PositionTracked) != 0;

        if (!positionValid && !positionTracked)
            return false;

        Vector3f pxrPosition = location.pose.Position;

        position = new Vector3(
            pxrPosition.x,
            pxrPosition.y,
            pxrPosition.z
        );

        return true;
    }

    // ============================================================
    // Primitive checks
    // ============================================================

    private bool IsExtendedEnter(FingerMetrics metrics)
    {
        return metrics.valid && metrics.straightness >= EXTENDED_ENTER;
    }

    private bool IsExtendedHold(FingerMetrics metrics)
    {
        return metrics.valid && metrics.straightness >= EXTENDED_RELEASE;
    }

    private bool IsBentEnter(FingerMetrics metrics)
    {
        return metrics.valid && metrics.straightness <= BENT_ENTER;
    }

    private bool IsBentHold(FingerMetrics metrics)
    {
        return metrics.valid && metrics.straightness <= BENT_RELEASE;
    }

    // ============================================================
    // Logging and signal
    // ============================================================

    private string FormatHandMetrics(HandMetrics m)
    {
        return
            "T=" + m.thumb.straightness.ToString("F2") +
            ", TP=" + m.thumb.palmRatio.ToString("F2") +
            ", I=" + m.index.straightness.ToString("F2") +
            ", M=" + m.middle.straightness.ToString("F2") +
            ", R=" + m.ring.straightness.ToString("F2") +
            ", L=" + m.little.straightness.ToString("F2") +
            ", D_I=" + m.thumbIndexDistanceNorm.ToString("F2") +
            ", D_M=" + m.thumbMiddleDistanceNorm.ToString("F2") +
            ", D_R=" + m.thumbRingDistanceNorm.ToString("F2") +
            ", D_L=" + m.thumbLittleDistanceNorm.ToString("F2") +
            ", D_Min=" + m.thumbMinFingerDistanceNorm.ToString("F2") +
            ", ExtEnter>=" + EXTENDED_ENTER.ToString("F2") +
            ", ExtRelease<" + EXTENDED_RELEASE.ToString("F2") +
            ", BentEnter<=" + BENT_ENTER.ToString("F2") +
            ", BentRelease>" + BENT_RELEASE.ToString("F2");
    }

    private void ReportControlGestureProgress(
    string handName,
    string handRole,
    string gestureName,
    float holdElapsed,
    float holdRequired,
    bool candidateActive,
    HandRuntimeState state)
    {
        if (handRole != "ControlHand")
            return;

        if (candidateActive)
        {
            if (Time.time < state.nextProgressReportTime)
                return;

            state.nextProgressReportTime =
                Time.time + CONTROL_PROGRESS_UPDATE_INTERVAL;
        }
        else
        {
            state.nextProgressReportTime = 0f;
        }

        SendGestureHoldProgress(
            handName,
            handRole,
            gestureName,
            holdElapsed,
            holdRequired,
            candidateActive
        );
    }

    private void SendGestureHoldProgress(
        string handName,
        string handRole,
        string gestureName,
        float holdElapsed,
        float holdRequired,
        bool candidateActive)
    {
        if (signalReceiver == null)
            return;

        MethodInfo method = signalReceiver.GetType().GetMethod(
            "OnPicoHandGestureHoldProgress",
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic,
            null,
            new Type[]
            {
            typeof(string),
            typeof(string),
            typeof(string),
            typeof(float),
            typeof(float),
            typeof(bool)
            },
            null
        );

        if (method == null)
            return;

        method.Invoke(
            signalReceiver,
            new object[]
            {
            handName,
            handRole,
            gestureName,
            holdElapsed,
            holdRequired,
            candidateActive
            }
        );
    }

    private void SendGestureSignal(string handName, string handRole, string gestureName)
    {
        if (signalReceiver == null)
        {
            Debug.LogWarning(
                "[GazeRI][CustomHandGesture] signalReceiver is not assigned."
            );
            return;
        }

        MethodInfo method3 = signalReceiver.GetType().GetMethod(
            "OnPicoHandPoseDebugDetected",
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic,
            null,
            new Type[] { typeof(string), typeof(string), typeof(string) },
            null
        );

        if (method3 != null)
        {
            method3.Invoke(
                signalReceiver,
                new object[] { handName, handRole, gestureName }
            );

            return;
        }

        MethodInfo method2 = signalReceiver.GetType().GetMethod(
            "OnPicoHandPoseDebugDetected",
            BindingFlags.Instance |
            BindingFlags.Public |
            BindingFlags.NonPublic,
            null,
            new Type[] { typeof(string), typeof(string) },
            null
        );

        if (method2 != null)
        {
            method2.Invoke(
                signalReceiver,
                new object[] { handName, gestureName }
            );

            return;
        }

        Debug.LogWarning(
            "[GazeRI][CustomHandGesture] Receiver does not have " +
            "OnPicoHandPoseDebugDetected(string, string, string) or " +
            "OnPicoHandPoseDebugDetected(string, string). Receiver=" +
            signalReceiver.name
        );
    }

    private void ResetHandState(HandRuntimeState state)
    {
        state.candidateGesture = CustomGestureType.None;
        state.activeGesture = CustomGestureType.None;
        state.candidateSince = -1f;
        state.mismatchSince = -1f;
        state.nextActiveGestureLogTime = 0f;
        state.nextProgressReportTime = 0f;
    }
}