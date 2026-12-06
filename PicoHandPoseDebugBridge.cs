using UnityEngine;

public class PicoHandPoseDebugBridge : MonoBehaviour
{
    public GazeIMUEyeTrackingManager manager;

    [Header("Debug Control")]
    public bool useCooldown = true;
    public float cooldownTime = 0.3f;

    private float lastSignalTime = -999f;

    private void Awake()
    {
        if (manager == null)
        {
            manager = FindObjectOfType<GazeIMUEyeTrackingManager>();
        }
    }

    public void SendDetectedSignal()
    {
        if (useCooldown && Time.time - lastSignalTime < cooldownTime)
        {
            return;
        }

        lastSignalTime = Time.time;

        string handSide;
        string gestureName;

        ParseHandPoseObjectName(gameObject.name, out handSide, out gestureName);

        Debug.Log(
            "[GazeRI][PicoHandPoseDebugBridge] Detected. " +
            "Object = " + gameObject.name +
            ", Hand = " + handSide +
            ", Gesture = " + gestureName +
            ", Time = " + Time.time.ToString("F2") +
            ", Frame = " + Time.frameCount
        );

        if (manager == null)
        {
            Debug.LogWarning("[PicoHandPoseDebugBridge] Manager is not assigned.");
            return;
        }

        manager.OnPicoHandPoseDebugDetected(handSide, gestureName);
    }

    private void ParseHandPoseObjectName(string objectName, out string handSide, out string gestureName)
    {
        handSide = "UnknownHand";
        gestureName = "UnknownGesture";

        if (string.IsNullOrEmpty(objectName))
            return;

        if (objectName.Contains("Right"))
        {
            handSide = "Right";
        }
        else if (objectName.Contains("Left"))
        {
            handSide = "Left";
        }

        string[] parts = objectName.Split('_');

        if (parts.Length >= 2)
        {
            gestureName = parts[parts.Length - 1];
        }
    }
}