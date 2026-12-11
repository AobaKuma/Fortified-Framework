using UnityEngine;

namespace Fortified
{
    /// <summary>
    /// 空射攔截彈的高度包絡（公尺），以發射高度為基準：上限 = 發射高度 + <see cref="climbAbove"/>；
    /// 下限 = 發射高度 − <see cref="lookDown"/>，且不低於 <see cref="minAltitude"/>。飛得越高的飛行器打得越高。
    /// </summary>
    public class AirToAirEnvelope
    {
        public float climbAbove = 3000f;
        public float lookDown = 2000f;
        public float minAltitude = 50f;

        public float MinFor(float launchAltitude) => Mathf.Max(minAltitude, launchAltitude - lookDown);
        public float MaxFor(float launchAltitude) => launchAltitude + climbAbove;
    }
}
