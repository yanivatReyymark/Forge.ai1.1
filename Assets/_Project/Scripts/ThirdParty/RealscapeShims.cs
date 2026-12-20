// Types the Realscape export references but does not ship.
//
// IsfaiaHDRP_171126 brings Realscape's map scripts (Tile, Georeference, the interactive camera's
// georeference panel) without the Realscape library they were compiled against. Missing types in
// Assembly-CSharp stop the whole project compiling, so these provide exactly what that code uses
// and nothing more. If Realscape ever ships the real library, delete this file.
//
// Georeference is worth keeping working rather than deleting: its origin lat/lon/alt is the anchor
// that ties Unity world coordinates to WGS84 - the same alignment the SITL plan needs.

using System;
using UnityEngine;

namespace Realscape.Utils
{
    /// <summary>Double-precision vector. Georeference uses it both as (east, north, up) and as (lat, lon, alt).</summary>
    [Serializable]
    public struct Vector3d
    {
        public double x, y, z;

        public Vector3d(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }

        public Vector3 ToVector3() => new Vector3((float)x, (float)y, (float)z);

        public override string ToString() => $"({x:F7}, {y:F7}, {z:F3})";
    }

    /// <summary>WGS84 geodetic &lt;-&gt; local East-North-Up, via ECEF. Angles in degrees, distances in metres.</summary>
    public static class GeoUtils
    {
        private const double A = 6378137.0;                 // WGS84 semi-major axis
        private const double F = 1.0 / 298.257223563;       // WGS84 flattening
        private const double E2 = F * (2.0 - F);            // first eccentricity squared
        private const double Deg = Math.PI / 180.0;

        /// <summary>Point (lat, lon, alt) to ENU metres relative to the origin. Returns (east, north, up).</summary>
        public static Vector3d LLAtoENU(double lat, double lon, double alt, double lat0, double lon0, double alt0)
        {
            ToEcef(lat, lon, alt, out double x, out double y, out double z);
            ToEcef(lat0, lon0, alt0, out double x0, out double y0, out double z0);
            double dx = x - x0, dy = y - y0, dz = z - z0;

            double sp = Math.Sin(lat0 * Deg), cp = Math.Cos(lat0 * Deg);
            double sl = Math.Sin(lon0 * Deg), cl = Math.Cos(lon0 * Deg);

            double e = -sl * dx + cl * dy;
            double n = -sp * cl * dx - sp * sl * dy + cp * dz;
            double u = cp * cl * dx + cp * sl * dy + sp * dz;
            return new Vector3d(e, n, u);
        }

        /// <summary>ENU metres (east, north, up) relative to the origin, to (lat, lon, alt).</summary>
        public static Vector3d ENUtoLLA(Vector3d enu, double lat0, double lon0, double alt0)
        {
            double sp = Math.Sin(lat0 * Deg), cp = Math.Cos(lat0 * Deg);
            double sl = Math.Sin(lon0 * Deg), cl = Math.Cos(lon0 * Deg);

            double dx = -sl * enu.x - sp * cl * enu.y + cp * cl * enu.z;
            double dy =  cl * enu.x - sp * sl * enu.y + cp * sl * enu.z;
            double dz =               cp * enu.y      + sp * enu.z;

            ToEcef(lat0, lon0, alt0, out double x0, out double y0, out double z0);
            FromEcef(x0 + dx, y0 + dy, z0 + dz, out double lat, out double lon, out double alt);
            return new Vector3d(lat, lon, alt);
        }

        private static void ToEcef(double lat, double lon, double alt, out double x, out double y, out double z)
        {
            double sp = Math.Sin(lat * Deg), cp = Math.Cos(lat * Deg);
            double n = A / Math.Sqrt(1.0 - E2 * sp * sp);
            x = (n + alt) * cp * Math.Cos(lon * Deg);
            y = (n + alt) * cp * Math.Sin(lon * Deg);
            z = (n * (1.0 - E2) + alt) * sp;
        }

        // Iterative inverse. Converges to sub-millimetre in a few steps anywhere away from the poles.
        private static void FromEcef(double x, double y, double z, out double lat, out double lon, out double alt)
        {
            double p = Math.Sqrt(x * x + y * y);
            lon = Math.Atan2(y, x);
            double phi = Math.Atan2(z, p * (1.0 - E2));
            double h = 0.0;
            for (int i = 0; i < 6; i++)
            {
                double s = Math.Sin(phi);
                double n = A / Math.Sqrt(1.0 - E2 * s * s);
                h = p / Math.Cos(phi) - n;
                phi = Math.Atan2(z, p * (1.0 - E2 * n / (n + h)));
            }
            lat = phi / Deg;
            lon /= Deg;
            alt = h;
        }
    }
}

namespace Realscape
{
    /// <summary>
    /// Placeholder for Realscape's landcover table (class index -> splat textures and detail prefabs).
    /// Tile only holds a reference to one; nothing in this project reads its contents. Existing table
    /// assets from Realscape will not bind to this stub - their script GUID points at the real library.
    /// </summary>
    public class LandcoverClassesDescriptor : ScriptableObject { }
}
