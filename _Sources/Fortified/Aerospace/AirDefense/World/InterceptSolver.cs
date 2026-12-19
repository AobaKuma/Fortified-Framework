using UnityEngine;
using Verse;

namespace Fortified
{
    public static class InterceptSolver
    {
        // Point defense: both objects follow the same great circle towards one another.
        public static bool TrySolve(IAirDefenseTrack track, Vector3 origin, float interceptorSpeed, out int ticks, out Vector3 point)
        {
            if (track.VariableSpeed) { return TrySolveGeneral(track, origin, interceptorSpeed, out ticks, out point); }
            float distance = MissileWorldUtility.SphericalDistance(origin.normalized, track.PositionAt(0).normalized);
            ticks = Mathf.Max(1, Mathf.CeilToInt(distance / Mathf.Max(0.0000001f, track.AngularSpeed + interceptorSpeed)));
            point = track.PositionAt(ticks);
            return ticks < track.TicksToArrival - AirDefenseTuningDef.Current.minInterceptMarginTicks;
        }

        /// <summary>
        /// Area defense: the target may cross the node's envelope instead of flying at it, so the head-on
        /// solution above does not apply. Solve g(t) = angle(origin, target(t)) - ω_i·t = 0 by bisection
        /// over [0, ETA]; g(0) > 0 and a hit exists exactly when g(ETA) ≤ 0.
        /// <paramref name="lead"/>: solve for a launch that many ticks from now; <paramref name="ticks"/> counts from the launch.
        /// </summary>
        public static bool TrySolveGeneral(IAirDefenseTrack track, Vector3 origin, float interceptorSpeed, out int ticks, out Vector3 point, int lead = 0)
        {
            ticks = 0;
            point = origin;
            int eta = track.TicksToArrival - lead;
            float speed = Mathf.Max(0.0000001f, interceptorSpeed);
            if (eta <= 0) { return false; }

            float Gap(int ahead)
                => MissileWorldUtility.SphericalDistance(origin.normalized, track.PositionAt(lead + ahead).normalized) - speed * ahead;

            if (Gap(eta) > 0f) { return false; }   // the target outruns the interceptor

            int lo = 0, hi = eta;
            for (int i = 0; i < 24 && hi - lo > 1; i++)
            {
                int mid = lo + (hi - lo) / 2;
                if (Gap(mid) <= 0f) { hi = mid; } else { lo = mid; }
            }
            ticks = hi;
            point = track.PositionAt(lead + hi);
            return ticks < eta - AirDefenseTuningDef.Current.minInterceptMarginTicks;
        }
    }
}
