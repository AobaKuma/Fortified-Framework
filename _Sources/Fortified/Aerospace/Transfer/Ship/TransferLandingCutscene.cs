using System;
using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Fortified
{
    /// <summary>
    /// 轉移艦的降落過場（2026-11-30）：離場過場 <see cref="TransferTakeoffCutscene"/> 倒著播。
    /// 擷取的是船體地圖上已經轉好朝向的船體（<see cref="ShipRotationUtility"/>），影像從推進方向遠處減速飛回降落位置、
    /// 開頭淡入、鏡頭從遠拉近，引擎全推力反推，最後一段收掉火焰並輕震一下；結束那一刻才真的搬進目的地（<c>onComplete</c>），影像同幀消失。
    /// 遊戲暫停（同離場）。外部模組可以繼承（<see cref="TransferPresentation.landingCutsceneClass"/>），建構子參數相同。
    /// </summary>
    public class TransferLandingCutscene : TransferTakeoffCutscene
    {
        private Sustainer thruster;

        private bool touchedDown;

        public TransferLandingCutscene(Map displayMap, Vector3 center, Action onComplete, Map captureMap = null, HashSet<IntVec3> cells = null)
            : base(displayMap, center, onComplete, captureMap, cells)
        {
        }

        protected override float Duration => 6f;

        /// <summary>反推引擎的持續音（演出的 thrusterLoopSound），沒有就不播。</summary>
        protected override void StartEffects()
        {
            SoundDef loop = Presentation.thrusterLoopSound;
            if (loop != null)
            {
                thruster = loop.TrySpawnSustainer(SoundInfo.OnCamera(MaintenanceType.PerFrame));
            }
        }

        protected override void UpdateEffects(float elapsed, float progress)
        {
            thruster?.Maintain();
            if (!touchedDown && progress >= 0.9f)
            {
                touchedDown = true;
                float shake = Presentation.cameraShake;
                if (shake > 0f)
                {
                    Find.CameraDriver.shaker.DoShake(0.12f * shake, 40);
                }
            }
        }

        protected override void StopEffects()
        {
            thruster?.End();
            thruster = null;
        }

        /// <summary>鏡頭從遠處拉近到降落位置。</summary>
        protected override float ZoomAt(float progress)
        {
            return Mathf.Lerp(Mathf.Min(InitialZoom * 1.6f, MaxZoom), InitialZoom, Mathf.SmoothStep(0f, 1f, progress));
        }

        /// <summary>從推進方向遠處飛回來，越接近越慢（離場位移的倒放）。</summary>
        protected override Vector3 ShipOffset(float progress)
        {
            return ThrustDirection * (InitialZoom * 4f * Mathf.Pow(1f - progress, 3.5f));
        }

        /// <summary>開頭 15% 淡入。</summary>
        protected override float FadeAt(float progress)
        {
            return 1f - Mathf.InverseLerp(0f, 0.15f, progress);
        }

        /// <summary>全推力反推，最後一段（接地）收掉。</summary>
        protected override float FlameAt(float progress)
        {
            return Mathf.InverseLerp(1f, 0.85f, progress);
        }
    }
}
