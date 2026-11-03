using SkiaSharp;

namespace squad_dma
{
    /// <summary>
    /// "Rotate map with player": the radar canvas is turned around the local player so the player always faces up. Set
    /// once per frame by the main form. Everything drawn on the map is rotated with the canvas; text is drawn upright
    /// through <see cref="Text"/>, and mouse positions go through <see cref="FromScreen"/> / <see cref="ToScreen"/>.
    /// </summary>
    internal static class MapRotation
    {
        public static bool Active { get; private set; }
        public static float Degrees { get; private set; }
        public static float PivotX { get; private set; }
        public static float PivotY { get; private set; }

        public static void Clear() => Active = false;

        /// <summary>Turns the map around (<paramref name="pivotX"/>, <paramref name="pivotY"/>) so a player looking <paramref name="yaw"/> degrees looks up.</summary>
        public static void Set(float pivotX, float pivotY, double yaw)
        {
            if (!double.IsFinite(yaw) || !float.IsFinite(pivotX) || !float.IsFinite(pivotY))
            {
                Active = false;
                return;
            }

            // A heading of yaw degrees is the direction (cos, sin) on the screen; up is -90
            Degrees = (float)(-90.0 - yaw);
            PivotX = pivotX;
            PivotY = pivotY;
            Active = true;
        }

        /// <summary>Where a point of the unrotated map ends up on the screen.</summary>
        public static SKPoint ToScreen(float x, float y)
        {
            if (!Active)
                return new SKPoint(x, y);
            return Turn(x, y, Degrees);
        }

        /// <summary>The point of the unrotated map under a screen position.</summary>
        public static SKPoint FromScreen(float x, float y)
        {
            if (!Active)
                return new SKPoint(x, y);
            return Turn(x, y, -Degrees);
        }

        private static SKPoint Turn(float x, float y, float degrees)
        {
            double r = degrees * Math.PI / 180.0;
            float cos = (float)Math.Cos(r), sin = (float)Math.Sin(r);
            float dx = x - PivotX, dy = y - PivotY;
            return new SKPoint(PivotX + dx * cos - dy * sin, PivotY + dx * sin + dy * cos);
        }

        /// <summary>Draws text at a point of the rotated canvas without turning the text itself.</summary>
        public static void Text(SKCanvas canvas, string text, float x, float y, SKPaint paint)
        {
            if (!Active)
            {
                canvas.DrawText(text, x, y, paint);
                return;
            }

            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(-Degrees);
            canvas.DrawText(text, 0, 0, paint);
            canvas.Restore();
        }
    }
}
