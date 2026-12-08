using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KSPShipyard
{
    /// <summary>Stock fairings in the editor read Camera.main to fade/explode their panels under the pointer
    /// (ModuleProceduralFairing.MouseFadeUpdate -> FairingPanel.GetCursorProximity) and to follow the pointer while a fairing
    /// is shaped (GetMouseXPlane/GetMouseLatOffset). In the immersive editor the flight camera (also tagged MainCamera) is on
    /// and posed in world/site coordinates, so Camera.main can be the flight camera: the panels, which live in editor
    /// coordinates, project to the wrong screen place and never fade. Those calls get the editor camera instead.</summary>
    [HarmonyPatch]
    internal static class FairingEditorCamera
    {
        private static readonly MethodInfo cameraMain = AccessTools.PropertyGetter(typeof(Camera), nameof(Camera.main));

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var n in new[] { "MouseFadeUpdate", "GetMouseXPlane", "GetMouseLatOffset" })
            {
                var m = AccessTools.Method(typeof(ModuleProceduralFairing), n);
                if (m != null) yield return m;
            }
        }

        public static Camera EditorCam()
        {
            if (HighLogic.LoadedSceneIsEditor && EditorCamera.Instance != null && EditorCamera.Instance.cam != null) return EditorCamera.Instance.cam;
            return Camera.main;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var cam = AccessTools.Method(typeof(FairingEditorCamera), nameof(EditorCam));
            foreach (var ins in code)
            {
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && Equals(ins.operand, cameraMain)) { ins.opcode = OpCodes.Call; ins.operand = cam; }
                yield return ins;
            }
        }
    }
}
