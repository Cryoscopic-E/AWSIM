// Copyright 2025 TIER IV, Inc.
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using UnityEngine;

namespace Awsim.Entity
{
    /// <summary>
    /// Controlling vehicle input via keyboard.
    /// </summary>
    /// ----- Default key binds -----
    /// up arrow            : Accelerate (ramps up while held)
    /// down arrow          : Deceleration (gentle on a tap, harder the longer it is held)
    /// left/right arrow    : Steering (turns while held, back to centre on release)
    /// D                   : Drive gear
    /// P                   : Parking gear
    /// R                   : Reverse gear
    /// N                   : Neutral gear
    /// 1                   : Left turn signal
    /// 2                   : Right turn signal
    /// 3                   : Hazard
    /// 4                   : Turn signal off
    public class AccelVehicleKeyboardInput : MonoBehaviour, IAccelVehicleInput
    {
        public string Name => "Keyboard";
        public float AccelerationInput { get; private set; }
        public float SteerAngleInput { get; private set; }
        public Gear GearInput { get; private set; } = Gear.Drive;
        public TurnIndicators TurnIndicatorsInput { get; private set; }
        public HazardLights HazardLightsInput { get; private set; }
        public bool SwitchAutonomous { get; private set; }

        [SerializeField] KeyCode _accelerationKey = KeyCode.UpArrow;
        [SerializeField] KeyCode _decelerationKey = KeyCode.DownArrow;
        [SerializeField] KeyCode _leftSteeringKey = KeyCode.LeftArrow;
        [SerializeField] KeyCode _rightSteeringKey = KeyCode.RightArrow;
        [SerializeField] KeyCode _driveGearKey = KeyCode.D;
        [SerializeField] KeyCode _parkingGearKey = KeyCode.P;
        [SerializeField] KeyCode _reverseGearKey = KeyCode.R;
        [SerializeField] KeyCode _neutralGearKey = KeyCode.N;
        [SerializeField] KeyCode _leftTurnSignalKey = KeyCode.Alpha1;
        [SerializeField] KeyCode _rightTurnSignalKey = KeyCode.Alpha2;
        [SerializeField] KeyCode _hazardSignalKey = KeyCode.Alpha3;
        [SerializeField] KeyCode _noneSignalKey = KeyCode.Alpha4;
        [SerializeField] KeyCode _switchAutonomousKey = KeyCode.C;
        // Keys ramp the controls like a foot and hands on a wheel, instead of jumping to full.
        [SerializeField] float _throttleRate = 1f;          // Pedal travel per second while the key is held (1 = full in 1 s).
        [SerializeField] float _brakeRamp = 4f;             // Brake travel per s^2: it comes on faster the longer the key is held.
        [SerializeField] float _pedalReleaseRate = 4f;
        [SerializeField] float _steerRate = 35f;            // Tire angle deg/s while an arrow is held.
        [SerializeField] float _steerReturnRate = 70f;      // Tire angle deg/s back to centre on release.
        [SerializeField] Component _readonlyVehicleComponent = null;
        IReadOnlyAccelVehicle _readonlyVehicle = null;
        float _pedal = 0;                                   // -1 (full brake) .. 1 (full throttle).
        float _brakeHeld = 0;                               // Seconds the brake key has been held.

        public void Initialize()
        {
            _readonlyVehicle = _readonlyVehicleComponent as IReadOnlyAccelVehicle;
        }

        public bool UpdateInputs()
        {
            bool isOverridden = false;


            // Get switch autonomous.
            SwitchAutonomous = false;
            if (Input.GetKey(_switchAutonomousKey))
                SwitchAutonomous = true;

            // Get acceleration: the pedal travels while its key is held and lifts on release.
            float pedalTarget = 0;
            if (Input.GetKey(_accelerationKey))
            {
                pedalTarget = 1;
                isOverridden = true;
            }
            else if (Input.GetKey(_decelerationKey))
            {
                pedalTarget = -1;
                isOverridden = true;
            }
            // Lifting a foot (no key, or the other pedal's key) is quicker than pressing.
            _brakeHeld = pedalTarget < 0 ? _brakeHeld + Time.deltaTime : 0;
            float pedalRate = pedalTarget == 0 || pedalTarget * _pedal < 0 ? _pedalReleaseRate
                : pedalTarget > 0 ? _throttleRate : _brakeRamp * _brakeHeld;
            _pedal = Mathf.MoveTowards(_pedal, pedalTarget, pedalRate * Time.deltaTime);
            AccelerationInput = _pedal * (_pedal > 0 ? _readonlyVehicle.MaxAccelerationInput : _readonlyVehicle.MaxDecelerationInput);

            // Get steering: the wheel turns while an arrow is held and comes back to centre on release.
            float steerTarget = 0;
            if (Input.GetKey(_leftSteeringKey))
            {
                steerTarget = _readonlyVehicle.MaxSteerTireAngleInput * -1;
                isOverridden = true;
            }
            else if (Input.GetKey(_rightSteeringKey))
            {
                steerTarget = _readonlyVehicle.MaxSteerTireAngleInput;
                isOverridden = true;
            }
            SteerAngleInput = Mathf.MoveTowards(SteerAngleInput, steerTarget,
                (steerTarget == 0 ? _steerReturnRate : _steerRate) * Time.deltaTime);

            // Get shift.
            if (Input.GetKey(_driveGearKey))
                GearInput = Gear.Drive;
            else if (Input.GetKey(_parkingGearKey))
                GearInput = Gear.Parking;
            else if (Input.GetKey(_reverseGearKey))
                GearInput = Gear.Reverse;
            else if (Input.GetKey(_neutralGearKey))
                GearInput = Gear.Neutral;
            else
                GearInput = _readonlyVehicle.GearInput;

            // Get turn signal.
            if (Input.GetKey(_leftTurnSignalKey))               // Left turn signal.
                TurnIndicatorsInput = TurnIndicators.Left;
            else if (Input.GetKey(_rightTurnSignalKey))         // Right turn signal.
                TurnIndicatorsInput = TurnIndicators.Right;
            else if (Input.GetKey(_noneSignalKey))              // None.
                TurnIndicatorsInput = TurnIndicators.None;
            else
                TurnIndicatorsInput = _readonlyVehicle.TurnIndicatorsInput;

            // Get hazard signal.
            if (Input.GetKeyDown(_hazardSignalKey))
            {
                if (HazardLightsInput == HazardLights.Enable)
                    HazardLightsInput = HazardLights.Disable;
                else
                    HazardLightsInput = HazardLights.Enable;
            }
            else
                HazardLightsInput = _readonlyVehicle.HazardLightsInput;

            return isOverridden;
        }
    }
}