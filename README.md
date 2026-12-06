# Exploring Expressive Gaze Interaction with IMU-Based Single-Finger Microgestures in Space-Constrained Extended Reality

This repository provides supplementary materials for the project.

## Demonstration Video

Watch the [demonstration video](https://www.youtube.com/watch?v=ifaCavl-Kgs).

## Development Environment

- Unity: 2021.3.28f1c1
- PICO Unity Integration SDK: 3.3.0 ([SDK resources](https://developer-cn.picoxr.com/resources/?platform=unity))

## Currently Available Materials

The current release contains the Unity C# scripts and configuration parameters for:

- Experimental scene construction and task management for Study 2 (`GazeIMUEyeTrackingManager.cs`), including both space-constrained object interaction scenes (`Test1` and `Test2`).
- Unity-side gaze target specification, interaction logic, and signal handling for GazeIMU and the comparison baselines (Dwell, EyeShadow, and GazeHand).
- Custom static hand-pose detection and signal bridging for the PICO Unity Integration SDK (`PicoCustomHandGestureDetector.cs` and `PicoHandPoseDebugBridge.cs`).

## Planned Release

The remaining project materials, including the complete GazeIMU recognition pipeline (CNN-BiLSTM training and user-adaptive calibration code), firmware/sensor acquisition scripts, and the two application prototypes, will be released upon publication.
