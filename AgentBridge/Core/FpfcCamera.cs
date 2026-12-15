using System;
using System.Reflection;
using UnityEngine;

namespace AgentBridge.Core
{
    /// <summary>
    /// SiraUtil's FPFC camera (SiraUtil.Tools.FPFC.SimpleCameraController), found by name so there's no SiraUtil
    /// reference. It rewrites the camera's local pose from its private targetCameraState every Input System
    /// update, so the pose is set there, not on the transform. Both controllers follow the camera in FPFC,
    /// which makes the menu laser point where the camera looks.
    /// </summary>
    internal class FpfcCamera
    {
        private const string TypeName = "SiraUtil.Tools.FPFC.SimpleCameraController";
        private static Type _type;
        private static FieldInfo _stateField;
        private static bool _searched;

        private readonly MonoBehaviour _controller;
        private readonly object _state;
        private readonly PropertyInfo _position, _yaw, _pitch, _roll;

        private FpfcCamera(MonoBehaviour controller)
        {
            _controller = controller;
            _state = _stateField.GetValue(controller);
            var t = _state.GetType();
            _position = t.GetProperty("Position");
            _yaw = t.GetProperty("Yaw");
            _pitch = t.GetProperty("Pitch");
            _roll = t.GetProperty("Roll");
        }

        /// <summary>The active FPFC camera controller, or null without SiraUtil or outside FPFC.</summary>
        public static FpfcCamera Find()
        {
            if (!_searched)
            {
                // Once per game: SiraUtil is loaded before any plugin starts, so a miss stays a miss
                _searched = true;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    _type = asm.GetType(TypeName, false);
                    if (_type != null) break;
                }
                _stateField = _type?.GetField("targetCameraState", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_type != null && _stateField == null)
                    Plugin.Log.Warn($"{TypeName} has no targetCameraState (SiraUtil changed?): look and press won't work.");
            }
            if (_type == null || _stateField == null) return null;
            foreach (var obj in UnityEngine.Object.FindObjectsOfType(_type))
            {
                if (obj is MonoBehaviour mb && mb.isActiveAndEnabled)
                    return new FpfcCamera(mb);
            }
            return null;
        }

        public Transform Transform => _controller.transform;
        public Camera Camera => _controller.GetComponent<Camera>();

        /// <summary>Local position (relative to the camera's parent, the player origin).</summary>
        public Vector3 LocalPosition
        {
            get => (Vector3)_position.GetValue(_state);
            set => _position.SetValue(_state, value);
        }

        public float Yaw
        {
            get => (float)_yaw.GetValue(_state);
            set => _yaw.SetValue(_state, value);
        }

        public float Pitch
        {
            get => (float)_pitch.GetValue(_state);
            set => _pitch.SetValue(_state, Mathf.Clamp(value, -89.9f, 89.9f));
        }

        public float Roll
        {
            get => (float)_roll.GetValue(_state);
            set => _roll.SetValue(_state, value);
        }

        private static Vector3? _homePosition;
        private static float _homeYaw, _homePitch;

        /// <summary>Remember the current pose as "home" (the player's spot when the menu became ready).</summary>
        public void RecordHome()
        {
            _homePosition = LocalPosition;
            _homeYaw = Yaw;
            _homePitch = Pitch;
        }

        public bool GoHome()
        {
            if (_homePosition == null) return false;
            LocalPosition = _homePosition.Value;
            Yaw = _homeYaw;
            Pitch = _homePitch;
            Roll = 0f;
            return true;
        }

        /// <summary>The target position in world space (the transform only catches up on the next Input System update).</summary>
        public Vector3 WorldPosition
        {
            get
            {
                var parent = Transform.parent;
                return parent != null ? parent.TransformPoint(LocalPosition) : LocalPosition;
            }
        }

        /// <summary>Turn toward a world point, keeping the position.</summary>
        public void LookAt(Vector3 world)
        {
            var parent = Transform.parent;
            var from = WorldPosition;
            var dir = world - from;
            if (parent != null) dir = parent.InverseTransformDirection(dir);
            if (dir.sqrMagnitude < 1e-8f) return;
            dir.Normalize();
            Yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            Pitch = -Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * Mathf.Rad2Deg;
            Roll = 0f;
        }

        /// <summary>Move to a world point.</summary>
        public void MoveTo(Vector3 world)
        {
            var parent = Transform.parent;
            LocalPosition = parent != null ? parent.InverseTransformPoint(world) : world;
        }
    }
}
