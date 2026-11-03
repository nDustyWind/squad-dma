using ImGuiNET;
using SkiaSharp;

namespace squad_dma.Menu
{
    /// <summary>Draws ImGui's draw lists onto a Skia canvas, so the menu shares the radar's surface.</summary>
    internal sealed unsafe class ImGuiSkiaRenderer : IDisposable
    {
        private SKImage _atlas;
        private SKShader _shader;
        private SKPaint _texturedPaint;   // glyphs and anti-aliased lines: the font atlas tinted by vertex colors
        private SKPaint _solidPaint;      // rectangles and fills: vertex colors only
        private int _atlasW, _atlasH;

        /// <summary>Uploads the font atlas. Call once after the fonts are added.</summary>
        public void BuildFontAtlas()
        {
            var io = ImGui.GetIO();
            io.Fonts.GetTexDataAsAlpha8(out byte* pixels, out int w, out int h);
            _atlasW = w;
            _atlasH = h;

            // Glyph coverage becomes white with that alpha (premultiplied), so vertex colors tint it
            using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
            byte* dst = (byte*)bmp.GetPixels();
            for (int i = 0; i < w * h; i++)
            {
                byte a = pixels[i];
                dst[i * 4] = a;
                dst[i * 4 + 1] = a;
                dst[i * 4 + 2] = a;
                dst[i * 4 + 3] = a;
            }

            _atlas?.Dispose();
            _shader?.Dispose();
            _texturedPaint?.Dispose();
            _solidPaint?.Dispose();
            _atlas = SKImage.FromBitmap(bmp);
            _shader = _atlas.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
            // Bilinear, as ImGui expects: the font is rasterized with horizontal oversampling
            _texturedPaint = new SKPaint { IsAntialias = false, Shader = _shader, FilterQuality = SKFilterQuality.Low };
            // White paint: vertex colors modulated with white are the vertex colors
            _solidPaint = new SKPaint { IsAntialias = false, Color = SKColors.White };
            io.Fonts.SetTexID((IntPtr)1);
            io.Fonts.ClearTexData();
        }

        public void Render(SKCanvas canvas, ImDrawDataPtr data)
        {
            if (_texturedPaint == null || data.CmdListsCount == 0)
                return;

            canvas.Save();
            for (int n = 0; n < data.CmdListsCount; n++)
            {
                var list = data.CmdLists[n];
                var vtx = (ImDrawVert*)list.VtxBuffer.Data;
                var idx = (ushort*)list.IdxBuffer.Data;

                for (int i = 0; i < list.CmdBuffer.Size; i++)
                {
                    var cmd = list.CmdBuffer[i];
                    if (cmd.UserCallback != IntPtr.Zero || cmd.ElemCount == 0)
                        continue;

                    var clip = new SKRect(cmd.ClipRect.X - data.DisplayPos.X, cmd.ClipRect.Y - data.DisplayPos.Y,
                                          cmd.ClipRect.Z - data.DisplayPos.X, cmd.ClipRect.W - data.DisplayPos.Y);
                    if (clip.Width <= 0 || clip.Height <= 0)
                        continue;

                    canvas.Save();
                    canvas.ClipRect(clip, SKClipOperation.Intersect, false);
                    DrawCommand(canvas, vtx, idx + cmd.IdxOffset, (int)cmd.ElemCount);
                    canvas.Restore();
                }
            }
            canvas.Restore();
        }

        /// <summary>
        /// Draws the triangles of one command in order. A triangle whose three corners point at the same atlas texel
        /// (every rectangle and fill) is drawn from vertex colors alone; the rest are textured. Runs of one kind are
        /// batched, so the draw order inside the command is kept.
        /// </summary>
        private void DrawCommand(SKCanvas canvas, ImDrawVert* vtx, ushort* idx, int elemCount)
        {
            int triangles = elemCount / 3;
            int runStart = 0;
            bool runSolid = false;
            for (int t = 0; t < triangles; t++)
            {
                var a = vtx + idx[t * 3];
                var b = vtx + idx[t * 3 + 1];
                var c = vtx + idx[t * 3 + 2];
                bool solid = a->uv.X == b->uv.X && b->uv.X == c->uv.X && a->uv.Y == b->uv.Y && b->uv.Y == c->uv.Y;
                if (t > runStart && solid != runSolid)
                {
                    Flush(canvas, vtx, idx, runStart, t, runSolid);
                    runStart = t;
                }
                runSolid = solid;
            }
            if (triangles > runStart)
                Flush(canvas, vtx, idx, runStart, triangles, runSolid);
        }

        private void Flush(SKCanvas canvas, ImDrawVert* vtx, ushort* idx, int from, int to, bool solid)
        {
            int count = (to - from) * 3;
            var pos = new SKPoint[count];
            var col = new SKColor[count];
            var tex = solid ? null : new SKPoint[count];
            for (int k = 0; k < count; k++)
            {
                var v = vtx + idx[from * 3 + k];
                pos[k] = new SKPoint(v->pos.X, v->pos.Y);
                uint c = v->col; // ABGR
                col[k] = new SKColor((byte)c, (byte)(c >> 8), (byte)(c >> 16), (byte)(c >> 24));
                if (tex != null)
                    tex[k] = new SKPoint(v->uv.X * _atlasW, v->uv.Y * _atlasH);
            }

            using var verts = solid
                ? SKVertices.CreateCopy(SKVertexMode.Triangles, pos, col)
                : SKVertices.CreateCopy(SKVertexMode.Triangles, pos, tex, col);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, solid ? _solidPaint : _texturedPaint);
        }

        public void Dispose()
        {
            _texturedPaint?.Dispose();
            _solidPaint?.Dispose();
            _shader?.Dispose();
            _atlas?.Dispose();
        }
    }
}
