using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace Planeta
{
    /// <summary>
    /// Entrada unificada: controles do Quest (API XR InputDevices, funciona com OpenXR)
    /// e teclado/mouse no desktop (Input System novo ou antigo, o que estiver ativo).
    /// </summary>
    public class AppInput
    {
        public struct Hand
        {
            public bool Valid;
            public Vector3 Position;     // espaço de rastreamento (filho do rig)
            public Quaternion Rotation;
            public bool Grip, GripDown;
            public bool Trigger, TriggerDown;
            public float TriggerValue;           // 0..1, gatilho analógico
            public bool Primary, PrimaryDown;     // A / X
            public bool Secondary, SecondaryDown; // B / Y
            public bool StickClick, StickClickDown;
            public Vector2 Stick;
            public bool AimValid;              // pose de apontar (OpenXR "pointer"), melhor para o raio
            public Vector3 AimPosition;
            public Quaternion AimRotation;
        }

        static readonly InputFeatureUsage<Vector3> PointerPosition = new InputFeatureUsage<Vector3>("PointerPosition");
        static readonly InputFeatureUsage<Quaternion> PointerRotation = new InputFeatureUsage<Quaternion>("PointerRotation");

        public Hand Left, Right;

        public void UpdateXR()
        {
            Read(XRNode.LeftHand, ref Left);
            Read(XRNode.RightHand, ref Right);
        }

        static void Read(XRNode node, ref Hand h)
        {
            var dev = InputDevices.GetDeviceAtXRNode(node);
            bool prevGrip = h.Grip, prevTrig = h.Trigger, prevA = h.Primary, prevB = h.Secondary, prevS = h.StickClick;
            h.Valid = dev.isValid;
            if (!h.Valid) { h.TriggerValue = 0f; h.Grip = h.Trigger = h.Primary = h.Secondary = h.StickClick = h.AimValid = false; h.Stick = Vector2.zero; }
            else
            {
                dev.TryGetFeatureValue(CommonUsages.devicePosition, out h.Position);
                dev.TryGetFeatureValue(CommonUsages.deviceRotation, out h.Rotation);
                dev.TryGetFeatureValue(CommonUsages.gripButton, out h.Grip);
                dev.TryGetFeatureValue(CommonUsages.triggerButton, out h.Trigger);
                if (!dev.TryGetFeatureValue(CommonUsages.trigger, out h.TriggerValue)) h.TriggerValue = h.Trigger ? 1f : 0f;
                dev.TryGetFeatureValue(CommonUsages.primaryButton, out h.Primary);
                dev.TryGetFeatureValue(CommonUsages.secondaryButton, out h.Secondary);
                dev.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out h.StickClick);
                dev.TryGetFeatureValue(CommonUsages.primary2DAxis, out h.Stick);
                h.AimValid = dev.TryGetFeatureValue(PointerPosition, out h.AimPosition)
                             && dev.TryGetFeatureValue(PointerRotation, out h.AimRotation);
            }
            h.GripDown = h.Grip && !prevGrip;
            h.TriggerDown = h.Trigger && !prevTrig;
            h.PrimaryDown = h.Primary && !prevA;
            h.SecondaryDown = h.Secondary && !prevB;
            h.StickClickDown = h.StickClick && !prevS;
        }

        public static bool HeadPose(out Vector3 pos, out Quaternion rot)
        {
            var dev = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
            pos = Vector3.zero; rot = Quaternion.identity;
            if (!dev.isValid) dev = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!dev.isValid) return false;
            bool ok = dev.TryGetFeatureValue(CommonUsages.centerEyePosition, out pos)
                      || dev.TryGetFeatureValue(CommonUsages.devicePosition, out pos);
            if (!dev.TryGetFeatureValue(CommonUsages.centerEyeRotation, out rot))
                dev.TryGetFeatureValue(CommonUsages.deviceRotation, out rot);
            return ok;
        }

        // ---------- Desktop ----------

        public enum K { Pause, Layer, Faster, Slower, NextParam, PrevParam, Left, Right, Reset, Light, Recenter, Panel, Parallel, EditMode, Undo, Redo, ToolNext }

        public static bool KeyDown(K k)
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return false;
            switch (k)
            {
                case K.Pause: return kb.spaceKey.wasPressedThisFrame;
                case K.Layer: return kb.lKey.wasPressedThisFrame;
                case K.Faster: return kb.equalsKey.wasPressedThisFrame || kb.numpadPlusKey.wasPressedThisFrame || kb.periodKey.wasPressedThisFrame;
                case K.Slower: return kb.minusKey.wasPressedThisFrame || kb.numpadMinusKey.wasPressedThisFrame || kb.commaKey.wasPressedThisFrame;
                case K.NextParam: return kb.tabKey.wasPressedThisFrame || kb.downArrowKey.wasPressedThisFrame;
                case K.PrevParam: return kb.upArrowKey.wasPressedThisFrame;
                case K.Reset: return kb.rKey.wasPressedThisFrame;
                case K.Light: return kb.fKey.wasPressedThisFrame;
                case K.Recenter: return kb.cKey.wasPressedThisFrame;
                case K.Panel: return kb.hKey.wasPressedThisFrame;
                case K.Parallel: return kb.oKey.wasPressedThisFrame;
                case K.EditMode: return kb.eKey.wasPressedThisFrame;
                case K.Undo: return CtrlHeld && !ShiftHeld && kb.zKey.wasPressedThisFrame;
                case K.Redo: return CtrlHeld && (kb.yKey.wasPressedThisFrame || (ShiftHeld && kb.zKey.wasPressedThisFrame));
                case K.ToolNext: return kb.tKey.wasPressedThisFrame;
            }
            return false;
#elif ENABLE_LEGACY_INPUT_MANAGER
            switch (k)
            {
                case K.Pause: return Input.GetKeyDown(KeyCode.Space);
                case K.Layer: return Input.GetKeyDown(KeyCode.L);
                case K.Faster: return Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.KeypadPlus) || Input.GetKeyDown(KeyCode.Period);
                case K.Slower: return Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.KeypadMinus) || Input.GetKeyDown(KeyCode.Comma);
                case K.NextParam: return Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.DownArrow);
                case K.PrevParam: return Input.GetKeyDown(KeyCode.UpArrow);
                case K.Reset: return Input.GetKeyDown(KeyCode.R);
                case K.Light: return Input.GetKeyDown(KeyCode.F);
                case K.Recenter: return Input.GetKeyDown(KeyCode.C);
                case K.Panel: return Input.GetKeyDown(KeyCode.H);
                case K.Parallel: return Input.GetKeyDown(KeyCode.O);
                case K.EditMode: return Input.GetKeyDown(KeyCode.E);
                case K.Undo: return CtrlHeld && !ShiftHeld && Input.GetKeyDown(KeyCode.Z);
                case K.Redo: return CtrlHeld && (Input.GetKeyDown(KeyCode.Y) || (ShiftHeld && Input.GetKeyDown(KeyCode.Z)));
                case K.ToolNext: return Input.GetKeyDown(KeyCode.T);
            }
            return false;
#else
            return false;
#endif
        }

        /// <summary>-1, 0 ou +1 enquanto setas esquerda/direita estão pressionadas.</summary>
        public static float AdjustAxis()
        {
#if ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            if (kb == null) return 0f;
            return (kb.rightArrowKey.isPressed ? 1f : 0f) - (kb.leftArrowKey.isPressed ? 1f : 0f);
#elif ENABLE_LEGACY_INPUT_MANAGER
            return (Input.GetKey(KeyCode.RightArrow) ? 1f : 0f) - (Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
#else
            return 0f;
#endif
        }

        /// <summary>Movimento do mouse (pixels) enquanto o botão esquerdo está pressionado.</summary>
        public static Vector2 MouseDrag()
        {
#if ENABLE_INPUT_SYSTEM
            var m = Mouse.current;
            if (m == null || !m.leftButton.isPressed) return Vector2.zero;
            return m.delta.ReadValue();
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (!Input.GetMouseButton(0)) return Vector2.zero;
            return new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 10f;
#else
            return Vector2.zero;
#endif
        }

        public static bool CtrlHeld
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                var kb = Keyboard.current; return kb != null && (kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed);
#elif ENABLE_LEGACY_INPUT_MANAGER
                return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#else
                return false;
#endif
            }
        }

        public static bool ShiftHeld
        {
            get
            {
#if ENABLE_INPUT_SYSTEM
                var kb = Keyboard.current; return kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
#elif ENABLE_LEGACY_INPUT_MANAGER
                return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
#else
                return false;
#endif
            }
        }

        /// <summary>Movimento do mouse (pixels) enquanto o botão direito está pressionado.</summary>
        public static Vector2 MouseDragRight()
        {
#if ENABLE_INPUT_SYSTEM
            var m = Mouse.current;
            if (m == null || !m.rightButton.isPressed) return Vector2.zero;
            return m.delta.ReadValue();
#elif ENABLE_LEGACY_INPUT_MANAGER
            if (!Input.GetMouseButton(1)) return Vector2.zero;
            return new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 10f;
#else
            return Vector2.zero;
#endif
        }

        public static float MouseScroll()
        {
#if ENABLE_INPUT_SYSTEM
            var m = Mouse.current;
            if (m == null) return 0f;
            // Unity 6 entrega ±1 por clique ("uniforme"); o modo antigo do Windows entrega ±120.
            // Normaliza os dois para 1 por clique da roda.
            float y = m.scroll.ReadValue().y;
            return Mathf.Abs(y) >= 20f ? y / 120f : y;
#elif ENABLE_LEGACY_INPUT_MANAGER
            return Input.mouseScrollDelta.y;
#else
            return 0f;
#endif
        }

        /// <summary>Posição do mouse em pixels (origem no canto inferior esquerdo, como no Unity).</summary>
        public static bool MouseState(out Vector2 pos, out bool held)
        {
#if ENABLE_INPUT_SYSTEM
            var m = Mouse.current;
            if (m == null) { pos = Vector2.zero; held = false; return false; }
            pos = m.position.ReadValue();
            held = m.leftButton.isPressed;
            return true;
#elif ENABLE_LEGACY_INPUT_MANAGER
            pos = Input.mousePosition;
            held = Input.GetMouseButton(0);
            return true;
#else
            pos = Vector2.zero; held = false; return false;
#endif
        }

        static readonly List<XRDisplaySubsystem> _displays = new List<XRDisplaySubsystem>();

        /// <summary>VR ligado: algum display XR (OpenXR) rodando. XRSettings.isDeviceActive sozinho pode ficar falso com o OpenXR.</summary>
        public static bool XRActive
        {
            get
            {
                if (XRSettings.isDeviceActive) return true;
                // OpenXR carregado (Quest no Link): a câmera já é do VR, mesmo antes de o óculos ir para a cabeça
                var gs = UnityEngine.XR.Management.XRGeneralSettings.Instance;
                if (gs != null && gs.Manager != null && gs.Manager.activeLoader != null) return true;
                SubsystemManager.GetSubsystems(_displays);
                foreach (var d in _displays) if (d.running) return true;
                return false;
            }
        }
    }
}
