using SkiaSharp;
using System.Reflection;

namespace squad_dma
{
    /// <summary>
    /// The radar's "Smooth Edges" switch. Skia has no global anti-aliasing flag, so the switch is applied to the shape
    /// paints themselves: every SKPaint of the radar renderer and of <see cref="SKPaints"/>. Paints that draw text
    /// (they carry a typeface or a text size) are left alone, since jagged text is never wanted.
    /// </summary>
    internal static class Antialias
    {
        private static bool? _applied;

        /// <summary>Current setting; paints created later (the icon paints) read it.</summary>
        public static bool On { get; private set; } = true;

        /// <summary>Applies <paramref name="on"/> when it differs from what was applied last. Cheap enough to call every frame.</summary>
        public static void Sync(bool on, RadarBatchRenderer renderer)
        {
            if (_applied == on)
                return;
            _applied = on;
            On = on;
            Apply(typeof(SKPaints), null, on);
            Apply(typeof(RadarBatchRenderer), renderer, on);
            renderer.RefreshTechPaints();
        }

        private static void Apply(Type type, object instance, bool on)
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | (instance == null ? BindingFlags.Static : BindingFlags.Instance);
            foreach (var f in type.GetFields(flags))
                if (f.FieldType == typeof(SKPaint) && f.GetValue(instance) is SKPaint p)
                    Set(p, on);
            foreach (var pr in type.GetProperties(flags))
                if (pr.PropertyType == typeof(SKPaint) && pr.GetIndexParameters().Length == 0 && pr.GetValue(instance) is SKPaint p)
                    Set(p, on);
        }

        private static void Set(SKPaint paint, bool on)
        {
            // A paint with a typeface or its own text size draws text
            if (paint.Typeface == null && paint.TextSize == 12f)
                paint.IsAntialias = on;
        }
    }
}
