using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// Active object-creation placement tool on the designer canvas (BarTender-style click-to-place).
    /// </summary>
    public enum CanvasPlacementTool
    {
        None = 0,
        Text = 1,
        Barcode1D = 2,
        Barcode2D = 3,
        Image = 4,
        Line = 5,
        Rect = 6
    }

    /// <summary>
    /// Builds and caches crisp BarTender-style placement cursors:
    /// a top-left crosshair (+) aligned precisely to the hotspot (7, 7) paired with
    /// a small object-type badge icon at the bottom-right.
    /// </summary>
    public static class CanvasPlacementCursorFactory
    {
        public const int CursorSizePx = 32;
        public const int HotspotX = 7;
        public const int HotspotY = 7;

        private static readonly ConcurrentDictionary<CanvasPlacementTool, Cursor> Cache = new();

        public static Cursor GetCursor(CanvasPlacementTool tool)
        {
            if (tool == CanvasPlacementTool.None)
            {
                return Cursors.Arrow;
            }

            return Cache.GetOrAdd(tool, CreatePlacementCursor);
        }

        private static Cursor CreatePlacementCursor(CanvasPlacementTool tool)
        {
            try
            {
                var rtb = RenderCursorBitmap(tool);
                var cursor = CreateCursorFromBitmapSource(rtb, HotspotX, HotspotY);
                return cursor ?? Cursors.Cross;
            }
            catch
            {
                return Cursors.Cross;
            }
        }

        private static RenderTargetBitmap RenderCursorBitmap(CanvasPlacementTool tool)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                // 1. Crosshair (+) centered precisely at (HotspotX, HotspotY) with white halo for contrast on dark areas
                var haloPen = new Pen(Brushes.White, 3.0)
                {
                    StartLineCap = PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat
                };
                var crossPen = new Pen(new SolidColorBrush(Color.FromRgb(15, 23, 42)), 1.4)
                {
                    StartLineCap = PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat
                };

                const double cx = HotspotX + 0.5;
                const double cy = HotspotY + 0.5;
                const double arm = 6.0;

                // White halo
                dc.DrawLine(haloPen, new Point(cx - arm, cy), new Point(cx + arm, cy));
                dc.DrawLine(haloPen, new Point(cx, cy - arm), new Point(cx, cy + arm));
                // Crisp dark crosshair
                dc.DrawLine(crossPen, new Point(cx - arm, cy), new Point(cx + arm, cy));
                dc.DrawLine(crossPen, new Point(cx, cy - arm), new Point(cx, cy + arm));

                // 2. Bottom-right object-type badge card (x=12..30, y=13..30)
                var badgeRect = new Rect(12.5, 13.5, 18.0, 16.5);
                var badgeBg = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
                var badgeBorder = new Pen(new SolidColorBrush(Color.FromRgb(15, 23, 42)), 1.0);
                dc.DrawRoundedRectangle(badgeBg, badgeBorder, badgeRect, 2.0, 2.0);

                var inkBrush = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                var accentBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204));
                var thinPen = new Pen(inkBrush, 1.2);

                switch (tool)
                {
                    case CanvasPlacementTool.Text:
                    {
                        var textPen = new Pen(inkBrush, 1.5)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        // Crisp 'T' glyph
                        dc.DrawLine(textPen, new Point(16.0, 17.0), new Point(27.0, 17.0));
                        dc.DrawLine(textPen, new Point(21.5, 17.0), new Point(21.5, 26.5));
                        dc.DrawLine(textPen, new Point(19.0, 26.5), new Point(24.0, 26.5));
                        break;
                    }

                    case CanvasPlacementTool.Barcode1D:
                    {
                        // Vertical bars of varying widths (BarTender-style 1D barcode badge)
                        dc.DrawRectangle(inkBrush, null, new Rect(14.5, 16.0, 1.4, 8.5));
                        dc.DrawRectangle(inkBrush, null, new Rect(17.0, 16.0, 0.9, 8.5));
                        dc.DrawRectangle(inkBrush, null, new Rect(19.0, 16.0, 1.8, 8.5));
                        dc.DrawRectangle(inkBrush, null, new Rect(22.0, 16.0, 1.0, 8.5));
                        dc.DrawRectangle(inkBrush, null, new Rect(24.0, 16.0, 1.6, 8.5));
                        dc.DrawRectangle(inkBrush, null, new Rect(26.8, 16.0, 1.2, 8.5));
                        // Tiny HRI dot hints below bars
                        dc.DrawRectangle(accentBrush, null, new Rect(16.5, 26.0, 2.2, 1.4));
                        dc.DrawRectangle(accentBrush, null, new Rect(20.4, 26.0, 2.2, 1.4));
                        dc.DrawRectangle(accentBrush, null, new Rect(24.3, 26.0, 2.2, 1.4));
                        break;
                    }

                    case CanvasPlacementTool.Barcode2D:
                    {
                        // 3 QR/DataMatrix finder corners + data modules
                        dc.DrawRectangle(null, thinPen, new Rect(15.0, 16.0, 4.2, 4.2));
                        dc.DrawRectangle(inkBrush, null, new Rect(16.4, 17.4, 1.4, 1.4));
                        dc.DrawRectangle(null, thinPen, new Rect(23.6, 16.0, 4.2, 4.2));
                        dc.DrawRectangle(inkBrush, null, new Rect(25.0, 17.4, 1.4, 1.4));
                        dc.DrawRectangle(null, thinPen, new Rect(15.0, 23.0, 4.2, 4.2));
                        dc.DrawRectangle(inkBrush, null, new Rect(16.4, 24.4, 1.4, 1.4));
                        dc.DrawRectangle(inkBrush, null, new Rect(22.0, 22.5, 1.8, 1.8));
                        dc.DrawRectangle(inkBrush, null, new Rect(25.0, 22.5, 1.8, 1.8));
                        dc.DrawRectangle(inkBrush, null, new Rect(23.5, 25.0, 1.8, 1.8));
                        dc.DrawRectangle(inkBrush, null, new Rect(26.2, 25.2, 1.6, 1.6));
                        break;
                    }

                    case CanvasPlacementTool.Image:
                    {
                        // Mountain + sun picture badge
                        dc.DrawEllipse(accentBrush, null, new Point(17.5, 18.2), 1.6, 1.6);
                        var geo = new StreamGeometry();
                        using (var ctx = geo.Open())
                        {
                            ctx.BeginFigure(new Point(14.5, 27.2), true, true);
                            ctx.LineTo(new Point(18.5, 22.0), true, false);
                            ctx.LineTo(new Point(21.5, 25.0), true, false);
                            ctx.LineTo(new Point(24.5, 20.5), true, false);
                            ctx.LineTo(new Point(28.5, 27.2), true, false);
                        }
                        geo.Freeze();
                        dc.DrawGeometry(inkBrush, null, geo);
                        break;
                    }

                    case CanvasPlacementTool.Line:
                    {
                        // Crisp horizontal separator line with small endpoint caps
                        var linePen = new Pen(inkBrush, 1.8)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round
                        };
                        dc.DrawLine(linePen, new Point(15.2, 21.8), new Point(27.8, 21.8));
                        dc.DrawEllipse(accentBrush, null, new Point(15.2, 21.8), 1.5, 1.5);
                        dc.DrawEllipse(accentBrush, null, new Point(27.8, 21.8), 1.5, 1.5);
                        break;
                    }

                    case CanvasPlacementTool.Rect:
                    {
                        // Crisp rectangle border
                        var rectPen = new Pen(inkBrush, 1.5);
                        dc.DrawRectangle(null, rectPen, new Rect(15.8, 17.2, 11.4, 9.0));
                        break;
                    }
                }
            }

            var rtb = new RenderTargetBitmap(CursorSizePx, CursorSizePx, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private static Cursor? CreateCursorFromBitmapSource(BitmapSource source, int hotspotX, int hotspotY)
        {
            var width = source.PixelWidth;
            var height = source.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[height * stride];
            source.CopyPixels(pixels, stride, 0);

            var bmi = new BITMAPV5HEADER
            {
                bV5Size = (uint)Marshal.SizeOf<BITMAPV5HEADER>(),
                bV5Width = width,
                bV5Height = -height, // top-down DIB
                bV5Planes = 1,
                bV5BitCount = 32,
                bV5Compression = BI_BITFIELDS,
                bV5RedMask = 0x00FF0000,
                bV5GreenMask = 0x0000FF00,
                bV5BlueMask = 0x000000FF,
                bV5AlphaMask = 0xFF000000
            };

            IntPtr colorBitmap = IntPtr.Zero;
            IntPtr maskBitmap = IntPtr.Zero;
            IntPtr hdc = GetDC(IntPtr.Zero);
            try
            {
                colorBitmap = CreateDIBSection(hdc, ref bmi, DIB_RGB_COLORS, out var bitsPtr, IntPtr.Zero, 0);
                if (colorBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
                {
                    return null;
                }

                Marshal.Copy(pixels, 0, bitsPtr, pixels.Length);
                maskBitmap = CreateBitmap(width, height, 1, 1, IntPtr.Zero);
                if (maskBitmap == IntPtr.Zero)
                {
                    return null;
                }

                var iconInfo = new ICONINFO
                {
                    fIcon = false,
                    xHotspot = hotspotX,
                    yHotspot = hotspotY,
                    hbmMask = maskBitmap,
                    hbmColor = colorBitmap
                };

                var iconHandle = CreateIconIndirect(ref iconInfo);
                if (iconHandle == IntPtr.Zero)
                {
                    return null;
                }

                var safeHandle = new SafeIconHandle(iconHandle);
                return CursorInteropHelper.Create(safeHandle);
            }
            finally
            {
                if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
                if (colorBitmap != IntPtr.Zero) DeleteObject(colorBitmap);
                if (maskBitmap != IntPtr.Zero) DeleteObject(maskBitmap);
            }
        }

        private const uint BI_BITFIELDS = 3;
        private const uint DIB_RGB_COLORS = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            [MarshalAs(UnmanagedType.Bool)]
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPV5HEADER
        {
            public uint bV5Size;
            public int bV5Width;
            public int bV5Height;
            public ushort bV5Planes;
            public ushort bV5BitCount;
            public uint bV5Compression;
            public uint bV5SizeImage;
            public int bV5XPelsPerMeter;
            public int bV5YPelsPerMeter;
            public uint bV5ClrUsed;
            public uint bV5ClrImportant;
            public uint bV5RedMask;
            public uint bV5GreenMask;
            public uint bV5BlueMask;
            public uint bV5AlphaMask;
            public uint bV5CSType;
            public int bV5EndpointsRedX;
            public int bV5EndpointsRedY;
            public int bV5EndpointsRedZ;
            public int bV5EndpointsGreenX;
            public int bV5EndpointsGreenY;
            public int bV5EndpointsGreenZ;
            public int bV5EndpointsBlueX;
            public int bV5EndpointsBlueY;
            public int bV5EndpointsBlueZ;
            public uint bV5GammaRed;
            public uint bV5GammaGreen;
            public uint bV5GammaBlue;
            public uint bV5Intent;
            public uint bV5ProfileData;
            public uint bV5ProfileSize;
            public uint bV5Reserved;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc,
            ref BITMAPV5HEADER pbmi,
            uint iUsage,
            out IntPtr ppvBits,
            IntPtr hSection,
            uint dwOffset);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        private sealed class SafeIconHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeIconHandle(IntPtr preexistingHandle) : base(ownsHandle: true)
            {
                SetHandle(preexistingHandle);
            }

            protected override bool ReleaseHandle()
            {
                return DestroyIcon(handle);
            }
        }
    }
}
