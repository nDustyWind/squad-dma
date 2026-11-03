namespace squad_dma
{
    /// <summary>
    /// Keeps text from landing on text. Labels are placed one at a time, most important first: each one is put where it
    /// wants to be, and slid past whatever was already placed there. A label that would have to move too far is dropped
    /// (<see cref="TryPlace"/> returns false), so a crowd shows its nearest members and not one unreadable pile.
    /// </summary>
    internal sealed class LabelPlacer
    {
        private struct Taken { public float L, T, R, B; }

        private const float Pad = 1f;          // empty space kept between two labels
        private const int MaxSlides = 8;       // collisions followed before giving up
        private const float MaxShiftBlocks = 3f; // a label may move at most this many of its own heights

        private readonly List<Taken> _taken = new(64);

        public void Begin() => _taken.Clear();

        /// <summary>
        /// Places a <paramref name="w"/> x <paramref name="h"/> block whose top-left is at (x, y). It slides down when
        /// <paramref name="dir"/> is 1 and up when it is -1; with <paramref name="bothWays"/> it tries the other way too.
        /// On success y is the final top and the spot is reserved.
        /// </summary>
        public bool TryPlace(float x, ref float y, float w, float h, int dir, bool bothWays = false)
        {
            if (Slide(x, y, w, h, dir, out float ny) || (bothWays && Slide(x, y, w, h, -dir, out ny)))
            {
                y = ny;
                _taken.Add(new Taken { L = x, T = ny, R = x + w, B = ny + h });
                return true;
            }
            return false;
        }

        private bool Slide(float x, float y0, float w, float h, int dir, out float y)
        {
            y = y0;
            float limit = h * MaxShiftBlocks;
            for (int n = 0; n < MaxSlides; n++)
            {
                int hit = -1;
                for (int i = 0; i < _taken.Count; i++)
                {
                    var t = _taken[i];
                    if (x < t.R + Pad && x + w + Pad > t.L && y < t.B + Pad && y + h + Pad > t.T)
                    {
                        hit = i;
                        break;
                    }
                }
                if (hit < 0)
                    return true;

                y = dir > 0 ? _taken[hit].B + Pad : _taken[hit].T - h - Pad;
                if (MathF.Abs(y - y0) > limit)
                    return false;
            }
            return false;
        }
    }
}
