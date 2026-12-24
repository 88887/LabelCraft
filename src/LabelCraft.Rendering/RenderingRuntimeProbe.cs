using SkiaSharp;

namespace LabelCraft.Rendering
{
    public static class RenderingRuntimeProbe
    {
        public static bool CanCreateNativeSurface()
        {
            using (var bitmap = new SKBitmap(8, 8, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                return bitmap.Width == 8 && bitmap.Height == 8;
            }
        }
    }
}
