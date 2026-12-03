# TheDilution Simulator (Unity 6.6 WebGL Digital Twin for Web Dashboard)

Dedicated Unity 6.6 (`6000.6.11f1`) URP WebGL Digital Twin project for **TheDilution Smart Medicine Delivery Dashboard**.
Separated cleanly from `TheDilution_DTwin` (which is reserved strictly for VR simulation).

## Included Systems
- **TheDilution Machine Enclosure**: L-shaped 2020 T-slot aluminum frame, clear acrylic panel, white panels, blue internal deck, 3 dilution cups + load cells (LC1–LC3), overhead dispensing manifold, Arduino/DHT11 electronics bay, linear actuator roof interlock, clickable front Emergency Stop button, 6-Slot Smart Medicine Pickup Tray with live LEDs & vials, and upright Red/Amber/Green Tower Light.
- **Elephant Robotics myCobot 280 Pi + Adaptive Electric Gripper**: Official URDF kinematic model (`elephantrobotics/mycobot_ros2`) with exact ROS→Unity transformations and 6-linkage parallel gripper articulation.
- **Bidirectional WebGL Dashboard Bridge** (`DigitalTwinWebBridge` + `TheDilutionBridge.jslib`): Receives live joint angles, gripper opening, tray status, roof interlock, tower light, theme, and camera presets from the dashboard, and sends 3D click events and live URDF TCP coordinates back.

## Rebuilding WebGL to Dashboard
Open this project in Unity `6000.6.11f1` and click:
`TheDilution -> Build & Publish WebGL to Dashboard`
