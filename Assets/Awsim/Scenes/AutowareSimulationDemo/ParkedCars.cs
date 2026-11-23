using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Awsim.Common;
using Awsim.Entity;

namespace Awsim.Scene.AutowareSimulationDemo
{
    /// <summary>
    /// Cars parked in the bays from the start: "--parked 1,1,1,0,1" on the command line puts a random model in
    /// every bay flagged 1, in the order of the bays ("[1,1,1,0,1]" is read the same).
    /// </summary>
    public class ParkedCars : MonoBehaviour
    {
        [Tooltip("Bay centres on the ground, forward = the heading of the parked car, in the order of the flags.")]
        [SerializeField] Transform[] _bays;
        [SerializeField] PoseVehicle[] _prefabs;
        [SerializeField] string _commandLineParam = "--parked";
        [Tooltip("The flags when the command line has none (e.g. in the Unity Editor). Empty: no car.")]
        [SerializeField] string _flags = "";

        readonly List<PoseVehicle> _cars = new List<PoseVehicle>();

        void Start()
        {
            var arg = (CommandLineUtility.GetCommandLineArg(_commandLineParam) ?? _flags).Trim('[', ']', ' ');
            if (arg == "")
                return;

            var flags = arg.Split(',').Select(f => f.Trim()).ToArray();
            if (flags.Length != _bays.Length || flags.Any(f => f != "0" && f != "1"))
            {
                Debug.LogError($"{_commandLineParam} {arg}: expected {_bays.Length} flags, each 0 or 1 (e.g. 1,1,1,0,1). No car parked.");
                return;
            }

            for (int i = 0; i < flags.Length; i++)
            {
                if (flags[i] == "0")
                    continue;

                var prefab = _prefabs[Random.Range(0, _prefabs.Length)];
                // The model's origin is at its rear axle: shifted so that its body is centred on the bay.
                var centre = new Vector3(prefab.Bounds.center.x, 0, prefab.Bounds.center.z);
                var car = Instantiate(prefab, _bays[i].position - _bays[i].rotation * centre, _bays[i].rotation, transform);
                car.Initialize();
                _cars.Add(car);
                Debug.Log($"{_commandLineParam}: {prefab.name} in bay {i + 1}");
            }
        }

        void Update()
        {
            foreach (var car in _cars)
                car.OnUpdate();
        }

        // Holds each car at its pose (PoseVehicle.PoseInput, set at Initialize) while gravity keeps it on the ground.
        void FixedUpdate()
        {
            foreach (var car in _cars)
                car.OnFixedUpdate();
        }
    }
}
