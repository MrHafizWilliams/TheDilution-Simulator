# TheDilution Simulator (Unity 6.6 WebGL Digital Twin for Web Dashboard)

Dedicated Unity 6.6 (`6000.6.11f1`) URP WebGL Digital Twin project for **TheDilution Smart Medicine Delivery Dashboard** (`MyCobot-Web-Dashboard--TheDilution-Project`).
Separated cleanly from `TheDilution-VRSimulator` (which hosts the full Meta Quest / First-Person Hospital VR Simulator).

## Included Systems
- **4-Station Sterile Dilution Compounding Workstation**: White-and-glass ISO-5 cleanroom isolator with:
  - **01 Empty Tray Area**: Dual multi-tier racks holding 24 empty sterile dosing bottles + staging pedestal.
  - **02 Microdosing & Mixing Station**: 8-Canister Rotary Carousel Dispenser (M1–M4 medicines + D1–D4 diluents), clamping nest, built-in Load Cell Scale with live digital LCD, Integrated Orbital Mixer, and Inline Barcode Labeler.
  - **03 Prepared Bottle Area**: 4-Slot numbered storage grid (1–4) with status LEDs & on-demand retrieval.
  - **04 Compartment Area**: Transparent Pickup Hatch with hinged glass door, keypad, and nurse/doctor pickup workflow.
  - **Safety & Telemetry**: Upright Red/Amber/Green Tower Light, Linear Actuator Roof Interlock, Emergency Stop button, overhead HEPA status banner, and 2K cleanroom signage.
- **Elephant Robotics myCobot 280 Pi + Adaptive Electric Gripper**: Official URDF kinematic model (`elephantrobotics/mycobot_ros2`) with exact ROS→Unity transformations and 6-linkage parallel gripper articulation.
- **Real-Time Bidirectional Remote-Control Bridge** (`DigitalTwinWebBridge` + `TheDilutionBridge.jslib`):
  - **WebGL Mode**: Receives 60 FPS live keyboard teleop (`J1..J6`), adaptive gripper state, compounding state machine, roof interlock, tower light, theme, and camera presets via `SendMessage`, while sending 3D clicks and live TCP coordinates back to the Dashboard.
  - **Unity Editor Mode**: Connects natively to `ws://127.0.0.1:8000/ws/teleop` (with UDP port `8888` auto-discovery and HTTP `/api/status` fallback) to mirror live Dashboard keyboard remote control directly in Play Mode.

## Rebuilding & Publishing WebGL to Dashboard
Open this project in Unity `6000.6.11f1` and click:
- `TheDilution -> Build Complete Digital Twin Scene` (rebuilds `Assets/Scenes/TheDilutionDigitalTwin.unity`)
- `TheDilution -> Build & Publish WebGL to Dashboard` (rebuilds the scene and exports `static/unity-twin/` directly into the Web Dashboard)
