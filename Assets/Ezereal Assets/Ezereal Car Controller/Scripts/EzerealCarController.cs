using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Ezereal
{
    public struct EzerealCarInputState : INetworkSerializable
    {
        public float currentAccelerationValue;
        public float targetSteerAngle;
        public float currentBrakeValue;
        public float currentHandbrakeValue;
        public AutomaticGears currentGear;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref currentAccelerationValue);
            serializer.SerializeValue(ref targetSteerAngle);
            serializer.SerializeValue(ref currentBrakeValue);
            serializer.SerializeValue(ref currentHandbrakeValue);

            int gear = (int)currentGear;
            serializer.SerializeValue(ref gear);
            currentGear = (AutomaticGears)gear;
        }
    }

    public class EzerealCarController : MonoBehaviour // This is the main system resposible for car control.
    {
        [Header("Ezereal References")]

        [SerializeField] EzerealLightController ezerealLightController;
        [SerializeField] EzerealSoundController ezerealSoundController;
        [SerializeField] EzerealWheelFrictionController ezerealWheelFrictionController;

        [Header("References")]

        public Rigidbody vehicleRB;
        public WheelCollider frontLeftWheelCollider;
        public WheelCollider frontRightWheelCollider;
        public WheelCollider rearLeftWheelCollider;
        public WheelCollider rearRightWheelCollider;
        WheelCollider[] wheels;

        [SerializeField] Transform frontLeftWheelMesh;
        [SerializeField] Transform frontRightWheelMesh;
        [SerializeField] Transform rearLeftWheelMesh;
        [SerializeField] Transform rearRightWheelMesh;

        [SerializeField] Transform steeringWheel;

        [SerializeField] TMP_Text currentGearTMP_UI;
        [SerializeField] TMP_Text currentGearTMP_Dashboard;

        [SerializeField] TMP_Text currentSpeedTMP_UI;
        [SerializeField] TMP_Text currentSpeedTMP_Dashboard;
        [SerializeField] Slider accelerationSlider;

        [Header("Settings")]
        public bool isStarted = true;

        public float maxForwardSpeed = 100f; // 100f default
        public float maxReverseSpeed = 30f; // 30f default
        public float horsePower = 1000f; // 100f0 default
        public float brakePower = 2000f; // 2000f default

        [Tooltip("Rear brake torque as a fraction of the front. Ezereal shipped with no rear brakes " +
                 "at all (0), which is survivable on the sports car it comes with and not on a " +
                 "3500 kg truck. Real vehicles are front-biased because braking transfers weight " +
                 "forward, so this is below 1 rather than at it.")]
        [Range(0f, 1f)] public float rearBrakeBias = 0.6f;
        public float handbrakeForce = 3000f; // 3000f default
        public float maxSteerAngle = 30f; // 30f default
        public float steeringSpeed = 5f; // 0.5f default
        public float stopThreshold = 1f; // 1f default. At what speed car will make a full stop
        public float decelerationSpeed = 0.5f; // 0.5f default
        public float maxSteeringWheelRotation = 360f; // 360 for real steering wheel. 120 would be more suitable for racing.

        [Header("Drive Type")]
        public DriveTypes driveType = DriveTypes.RWD;

        [Header("Gearbox")]
        public AutomaticGears currentGear = AutomaticGears.Drive;

        [Header("Debug Info")]
        public bool stationary = true;
        [SerializeField] float currentSpeed = 0f;
        [SerializeField] float currentAccelerationValue = 0f;
        [SerializeField] float currentBrakeValue = 0f;
        [SerializeField] float currentHandbrakeValue = 0f;
        [SerializeField] float currentSteerAngle = 0f;
        [SerializeField] float targetSteerAngle = 0f;
        [SerializeField] float FrontLeftWheelRPM = 0f;
        [SerializeField] float FrontRightWheelRPM = 0f;
        [SerializeField] float RearLeftWheelRPM = 0f;
        [SerializeField] float RearRightWheelRPM = 0f;

        [SerializeField] float speedFactor = 0f; // Leave at zero. Responsible for smooth acceleration and near-top-speed slowdown.

        [Header("Networking")]
        public bool isController = false;
        public bool isRemoted = false;
        private NetTruck netTruck;

        private void Awake()
        {
            wheels = new WheelCollider[]
            {
            frontLeftWheelCollider,
            frontRightWheelCollider,
            rearLeftWheelCollider,
            rearRightWheelCollider,
            };

            if (ezerealLightController == null)
            {
                Debug.LogWarning("EzerealLightController reference is missing. Ignore or attach one if you want to have light controls.");
            }

            if (ezerealSoundController == null)
            {
                Debug.LogWarning("EzerealSoundController reference is missing. Ignore or attach one if you want to have engine sounds.");
            }

            if (ezerealWheelFrictionController == null)
            {
                Debug.LogWarning("EzerealWheelFrictionController reference is missing. Ignore or attach one if you want to have friction controls.");
            }

            if (vehicleRB == null)
            {
                Debug.LogError("VehicleRB reference is missing for EzerealCarController!");
            }

            if (isStarted)
            {
                Debug.Log("Car is started.");

                if (ezerealLightController != null)
                {
                    ezerealLightController.MiscLightsOn();
                }

                if (ezerealSoundController != null)
                {
                    ezerealSoundController.TurnOnEngineSound();
                }
            }

            netTruck = GetComponentInParent<NetTruck>();
        }

        /// <summary>Forge: start the engine if it is off (used when an autopilot takes the vehicle).</summary>
        public void EnsureStarted()
        {
            if (isStarted) return;
            bool clock = externalClock;
            externalClock = false;
            OnStartCar();
            externalClock = clock;
        }

        void OnStartCar()
        {
            // Forge: Alt is also half of Alt+Tab. While ArduPilot owns the vehicle, switching to
            // another window must not switch the engine off under the autopilot.
            if (externalClock) return;

            isStarted = !isStarted;

            if (isStarted)
            {
                Debug.Log("Car started.");

                if (ezerealLightController != null)
                {
                    ezerealLightController.MiscLightsOn();
                }

                if (ezerealSoundController != null)
                {
                    ezerealSoundController.TurnOnEngineSound();
                }

            }
            else if (!isStarted)
            {
                Debug.Log("Car turned off");

                if (ezerealLightController != null)
                {
                    ezerealLightController.AllLightsOff();
                }

                if (ezerealSoundController != null)
                {
                    ezerealSoundController.TurnOffEngineSound();
                }

                frontLeftWheelCollider.motorTorque = 0;
                frontRightWheelCollider.motorTorque = 0;
                rearLeftWheelCollider.motorTorque = 0;
                rearRightWheelCollider.motorTorque = 0;
            }


        }

        void OnAccelerate(InputValue accelerationValue)
        {
            if (!isRemoted && KeyboardAccepted)   // Forge: the keyboard is ignored while ArduPilot owns the vehicle
                SetCurrentAccelerationValue(accelerationValue.Get<float>());
            //Debug.Log("Acceleration: " + currentAccelerationValue.ToString());
        }

        public void SetCurrentAccelerationValue(float value)
        {
            currentAccelerationValue = value;
        }

        void Acceleration()
        {
            if (isStarted)
            {
                if (currentGear == AutomaticGears.Drive)
                {
                    // Calculate how close the car is to top speed
                    // as a number from zero to one
                    speedFactor = Mathf.InverseLerp(0, maxForwardSpeed, currentSpeed);

                    // Use that to calculate how much torque is available 
                    // (zero torque at top speed)
                    float currentMotorTorque = Mathf.Lerp(horsePower, 0, speedFactor);

                    if (currentAccelerationValue > 0f && currentSpeed < maxForwardSpeed)
                    {
                        if (driveType == DriveTypes.RWD)
                        {
                            rearLeftWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                            rearRightWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                        }
                        else if (driveType == DriveTypes.FWD)
                        {
                            frontLeftWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                            frontRightWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                        }
                        else if (driveType == DriveTypes.AWD)
                        {
                            frontLeftWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                            frontRightWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                            rearLeftWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                            rearRightWheelCollider.motorTorque = currentMotorTorque * currentAccelerationValue;
                        }
                    }
                    else
                    {
                        frontLeftWheelCollider.motorTorque = 0;
                        frontRightWheelCollider.motorTorque = 0;
                        rearLeftWheelCollider.motorTorque = 0;
                        rearRightWheelCollider.motorTorque = 0;
                    }
                }

                if (currentGear == AutomaticGears.Reverse)
                {
                    if (currentAccelerationValue > 0f && currentSpeed > -maxReverseSpeed)
                    {
                        // Stock: reverse is on/off at full power. Forge: an autopilot's reverse throttle is
                        // proportional, so keep its value under an external clock.
                        if (KeyboardAccepted) currentAccelerationValue = 1; //Invert Acceleration value

                        if (driveType == DriveTypes.RWD)
                        {
                            rearLeftWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                            rearRightWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                        }
                        else if (driveType == DriveTypes.FWD)
                        {
                            frontLeftWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                            frontRightWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                        }
                        else if (driveType == DriveTypes.AWD)
                        {
                            frontLeftWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                            frontRightWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                            rearLeftWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                            rearRightWheelCollider.motorTorque = -currentAccelerationValue * horsePower;
                        }

                    }
                    else
                    {
                        frontLeftWheelCollider.motorTorque = 0;
                        frontRightWheelCollider.motorTorque = 0;
                        rearLeftWheelCollider.motorTorque = 0;
                        rearRightWheelCollider.motorTorque = 0;
                    }
                }

                UpdateAccelerationSlider();
            }
        }

        void OnBrake(InputValue brakeValue)
        {
            if (!isRemoted && KeyboardAccepted)   // Forge: the keyboard is ignored while ArduPilot owns the vehicle
                SetCurrentBrakeValue(brakeValue.Get<float>());
        }

        public void SetCurrentBrakeValue(float value)
        {
            currentBrakeValue = value;
            //Debug.Log("Brake:" + currentBrakeValue.ToString());

            if (isStarted && ezerealLightController != null)
            {
                if (currentBrakeValue > 0)
                {
                    ezerealLightController.BrakeLightsOn();
                }
                else
                {
                    ezerealLightController.BrakeLightsOff();
                }
            }
        }

        /// <summary>
        /// Service brake, on all four wheels.
        ///
        /// Stock Ezereal braked the front axle only and never touched the rear, so half the
        /// available grip did no braking at all - on a 3500 kg vehicle that is a long stop and a
        /// nose-down attitude under every brake application.
        ///
        /// This writes the rear every FixedUpdate, including the zero, which is what lets
        /// Handbraking() stop resetting it - see the note there.
        /// </summary>
        void Braking()
        {
            float front = currentBrakeValue > 0f ? currentBrakeValue * brakePower : 0f;

            frontLeftWheelCollider.brakeTorque = front;
            frontRightWheelCollider.brakeTorque = front;

            rearLeftWheelCollider.brakeTorque = front * rearBrakeBias;
            rearRightWheelCollider.brakeTorque = front * rearBrakeBias;
        }

        void OnHandbrake(InputValue handbrakeValue)
        {
            if (!isRemoted && KeyboardAccepted)   // Forge: the keyboard is ignored while ArduPilot owns the vehicle
                SetCurrentHandbrakeValue(handbrakeValue.Get<float>());
        }

        public void SetCurrentHandbrakeValue(float value)
        {
            currentHandbrakeValue = value;

            if (isStarted)
            {
                if (currentHandbrakeValue > 0)
                {
                    if (ezerealWheelFrictionController != null)
                    {
                        ezerealWheelFrictionController.StartDrifting(currentHandbrakeValue);
                    }

                    if (ezerealLightController != null)
                    {
                        ezerealLightController.HandbrakeLightOn();
                    }
                }
                else
                {
                    if (ezerealWheelFrictionController != null)
                    {
                        ezerealWheelFrictionController.StopDrifting();
                    }

                    if (ezerealLightController != null)
                    {
                        ezerealLightController.HandbrakeLightOff();
                    }
                }
            }
        }

        /// <summary>
        /// Handbrake: locks the rear axle, overriding whatever the service brake asked for - it is
        /// the stronger of the two and is meant to break traction.
        ///
        /// There is no else-branch any more, and that is deliberate. This runs *after* Braking() in
        /// FixedUpdate, and the old version reset the rear brakeTorque to 0 whenever the handbrake
        /// was released - which, once the service brake started writing the rear too, silently
        /// erased it every single frame. Braking() already writes the rear unconditionally, so
        /// there is nothing left here to clear.
        /// </summary>
        void Handbraking()
        {
            if (currentHandbrakeValue <= 0f) return;

            rearLeftWheelCollider.motorTorque = 0;
            rearRightWheelCollider.motorTorque = 0;
            rearLeftWheelCollider.brakeTorque = currentHandbrakeValue * handbrakeForce;
            rearRightWheelCollider.brakeTorque = currentHandbrakeValue * handbrakeForce;
        }

        void OnSteer(InputValue turnValue)
        {
            if (!isRemoted && KeyboardAccepted)   // Forge: the keyboard is ignored while ArduPilot owns the vehicle
                SetTargetSteerAngle(turnValue.Get<float>() * maxSteerAngle);
        }

        public void SetTargetSteerAngle(float value)
        {
            targetSteerAngle = value;
        }

        /// <summary>
        /// Forge: set by an autopilot bridge (ArduPilotBridge). The wheels then take exactly the
        /// commanded angle - no speed-based reduction and no smoothing lag. An autopilot shapes its
        /// own steering, and a hidden filter between it and the wheels makes its tuning wrong.
        /// </summary>
        [System.NonSerialized] public bool directSteering;

        void Steering()
        {
            if (directSteering)
            {
                currentSteerAngle = Mathf.Clamp(targetSteerAngle, -maxSteerAngle, maxSteerAngle);
            }
            else
            {
                float adjustedspeedFactor = Mathf.InverseLerp(20, maxForwardSpeed, currentSpeed); //minimum speed affecting steerAngle is 20
                float adjustedTurnAngle = targetSteerAngle * (1 - adjustedspeedFactor); //based on current speed.
                currentSteerAngle = Mathf.Lerp(currentSteerAngle, adjustedTurnAngle, _stepDt * steeringSpeed);
            }

            frontLeftWheelCollider.steerAngle = currentSteerAngle;
            frontRightWheelCollider.steerAngle = currentSteerAngle;

            UpdateWheel(frontLeftWheelCollider, frontLeftWheelMesh);
            UpdateWheel(frontRightWheelCollider, frontRightWheelMesh);
            UpdateWheel(rearLeftWheelCollider, rearLeftWheelMesh);
            UpdateWheel(rearRightWheelCollider, rearRightWheelMesh);
        }

        void Slowdown()
        {
            // The !isRemoted guard matches Acceleration/Braking/Handbraking/Steering; Slowdown was
            // the only one in the FixedUpdate chain missing it, so a remotely driven truck still
            // had its velocity written locally.
            //
            // The isKinematic guard covers the cases where the body is not simulated at all -
            // replay mode, and play mode teardown. Writing velocity to a kinematic Rigidbody does
            // nothing except log "Setting linear velocity of a kinematic body is not supported"
            // every FixedUpdate.
            if (isRemoted || vehicleRB == null || vehicleRB.isKinematic)
                return;

            {
                if (currentAccelerationValue == 0 && currentBrakeValue == 0 && currentHandbrakeValue == 0)
                {
#if UNITY_6000_0_OR_NEWER
                    vehicleRB.linearVelocity = Vector3.Lerp(vehicleRB.linearVelocity, Vector3.zero, _stepDt * decelerationSpeed);
#else
                    vehicleRB.velocity = Vector3.Lerp(vehicleRB.velocity, Vector3.zero, _stepDt * decelerationSpeed);
#endif
                }
            }
        }

        void OnDownShift()
        {
            if (!isRemoted && KeyboardAccepted)
                SetGear(currentGear - 1);
        }

        void OnUpShift()
        {
            if (!isRemoted && KeyboardAccepted)   // Forge: the keyboard is ignored while ArduPilot owns the vehicle
                SetGear(currentGear + 1);
        }

        public void SetGear(AutomaticGears newGear)
        {
            if (newGear == currentGear)
                return;

            AutomaticGears previousGear = currentGear;
            currentGear = newGear;

            // Update UI text
            switch (currentGear)
            {
                case AutomaticGears.Reverse:
                    UpdateGearText("R");
                    break;

                case AutomaticGears.Neutral:
                    UpdateGearText("N");
                    break;

                case AutomaticGears.Drive:
                    UpdateGearText("D");
                    break;
            }

            // Handle reverse lights transitions
            if (isStarted && ezerealLightController != null)
            {
                if (previousGear != AutomaticGears.Reverse && currentGear == AutomaticGears.Reverse)
                {
                    ezerealLightController.ReverseLightsOn();
                }
                else if (previousGear == AutomaticGears.Reverse && currentGear != AutomaticGears.Reverse)
                {
                    ezerealLightController.ReverseLightsOff();
                }
            }
        }


        private void FixedUpdate()
        {
            if (isController)
            {
                EzerealCarInputState currentState = new EzerealCarInputState();
                currentState.currentAccelerationValue   = currentAccelerationValue;
                currentState.targetSteerAngle           = targetSteerAngle;
                currentState.currentBrakeValue          = currentBrakeValue;
                currentState.currentHandbrakeValue      = currentHandbrakeValue;
                currentState.currentGear                = currentGear;
                netTruck.SubmitTruckInput(currentState, netTruck.GetComponent<NetworkObject>().OwnerClientId);
                return;
            }

            // Forge: under an external physics clock (ArduPilot hard lockstep) the bridge calls
            // StepControls once per physics substep instead, so controls advance with sim time.
            if (externalClock) return;

            StepBody(Time.deltaTime);
        }

        /// <summary>
        /// Forge: set by ArduPilotBridge while it owns the physics clock. FixedUpdate then does nothing
        /// and the bridge calls <see cref="StepControls"/> right before every Physics.Simulate, so
        /// torques, braking and the speed reading follow simulation time, not wall time.
        /// </summary>
        [System.NonSerialized] public bool externalClock;

        /// <summary>
        /// Forge: lets the keyboard drive while an autopilot still owns the physics clock (ArduPilotBridge
        /// manual override). Lockstep keeps running, so ArduPilot keeps seeing the vehicle move.
        /// </summary>
        [System.NonSerialized] public bool keyboardOverride;

        bool KeyboardAccepted => !externalClock || keyboardOverride;

        private float _stepDt = 0.02f;

        /// <summary>Forge: one control update of <paramref name="dt"/> seconds (see externalClock).</summary>
        public void StepControls(float dt)
        {
            if (isController) return;
            StepBody(dt);
        }

        private void StepBody(float dt)
        {
            _stepDt = dt;

            Acceleration();

            Braking();

            Handbraking();

            Steering();

            Slowdown();

            RotateSteeringWheel();

            if
                (
                    Mathf.Abs(frontLeftWheelCollider.rpm) < stopThreshold &&
                    Mathf.Abs(frontRightWheelCollider.rpm) < stopThreshold &&
                    Mathf.Abs(rearLeftWheelCollider.rpm) < stopThreshold &&
                    Mathf.Abs(rearRightWheelCollider.rpm) < stopThreshold
                )
            {
                stationary = true;
            }
            else
            {
                stationary = false;
            }

            if (vehicleRB != null) // Unity uses m/s as for default. So I convert from m/s to km/h. For mph use 2.23694f instead of 3.6f.
            {
#if UNITY_6000_0_OR_NEWER
                currentSpeed = Vector3.Dot(vehicleRB.gameObject.transform.forward, vehicleRB.linearVelocity);
                currentSpeed *= 3.6f;
                UpdateSpeedText(currentSpeed);
#else
                currentSpeed = Vector3.Dot(vehicleRB.gameObject.transform.forward, vehicleRB.velocity);
                currentSpeed *= 3.6f; 
                UpdateSpeedText(currentSpeed);
#endif

            }


            FrontLeftWheelRPM = frontLeftWheelCollider.rpm;
            FrontRightWheelRPM = frontRightWheelCollider.rpm;
            RearLeftWheelRPM = rearLeftWheelCollider.rpm;
            RearRightWheelRPM = rearRightWheelCollider.rpm;
        }

        private void UpdateWheel(WheelCollider col, Transform mesh)
        {
            col.GetWorldPose(out Vector3 position, out Quaternion rotation);
            mesh.SetPositionAndRotation(position, rotation);
        }


        void RotateSteeringWheel()
        {
            // Optional, like ezerealLightController above: none of the vehicles in this project
            // model a steering wheel, and without this guard it threw every FixedUpdate.
            if (steeringWheel == null)
                return;

            float currentXAngle = steeringWheel.transform.localEulerAngles.x; // Maximum steer angle in degrees

            // Calculate the rotation based on the steer angle
            float normalizedSteerAngle = Mathf.Clamp(frontLeftWheelCollider.steerAngle, -maxSteerAngle, maxSteerAngle);
            float rotation = Mathf.Lerp(maxSteeringWheelRotation, -maxSteeringWheelRotation, (normalizedSteerAngle + maxSteerAngle) / (2 * maxSteerAngle));

            // Set the local rotation of the steering wheel
            steeringWheel.localRotation = Quaternion.Euler(currentXAngle, 0, rotation);
        }

        void UpdateGearText(string gear)
        {
            currentGearTMP_UI.text = gear;
            currentGearTMP_Dashboard.text = gear;
        }

        void UpdateSpeedText(float speed)
        {
            speed = Mathf.Abs(speed);

            currentSpeedTMP_UI.text = speed.ToString("F0");
            currentSpeedTMP_Dashboard.text = speed.ToString("F0");
        }

        void UpdateAccelerationSlider()
        {
            if (currentGear == AutomaticGears.Drive || currentGear == AutomaticGears.Reverse)
            {
                accelerationSlider.value = Mathf.Lerp(accelerationSlider.value, currentAccelerationValue, Time.deltaTime * 15f);
            }
            else
            {
                accelerationSlider.value = 0;
            }
        }

        public bool InAir()
        {
            foreach (WheelCollider wheel in wheels)
            {
                if (wheel.GetGroundHit(out _))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
