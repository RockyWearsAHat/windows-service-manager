using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceManager.Utils
{
    internal sealed class BorderlessTabControl : TabControl
    {
        private const int TCM_ADJUSTRECT = 0x1328;
        private const int WM_ERASEBKGND = 0x0014;
        private const int WM_PAINT = 0x000F;

        public BorderlessTabControl()
        {
            // Reduce flicker when we mask native borders.
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            UpdateStyles();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_ERASEBKGND && !DesignMode)
            {
                // The native tab control tends to erase with a default (often white) brush.
                // Fill the full client area with our BackColor so the header strip matches the form theme.
                try
                {
                    using var g = Graphics.FromHdc(m.WParam);
                    using var brush = new SolidBrush(BackColor);
                    g.FillRectangle(brush, ClientRectangle);
                    m.Result = (IntPtr)1;
                    return;
                }
                catch
                {
                    // Fall back to default processing if something goes wrong.
                }
            }

            if (m.Msg == TCM_ADJUSTRECT && !DesignMode)
            {
                // Expand the display rectangle so the native border is effectively hidden.
                var rect = Marshal.PtrToStructure<RECT>(m.LParam);
                rect.Left -= 6;
                rect.Top -= 6;
                rect.Right += 6;
                rect.Bottom += 6;
                Marshal.StructureToPtr(rect, m.LParam, true);
            }

            base.WndProc(ref m);

            if (m.Msg == WM_PAINT && !DesignMode)
            {
                // Some visual styles still draw a 1px border around the page area (often white).
                // Mask it with BackColor so the tab control appears borderless.
                try
                {
                    var display = DisplayRectangle;
                    using var g = Graphics.FromHwnd(Handle);
                    using var brush = new SolidBrush(BackColor);

                    const int thickness = 2;

                    // Left border area
                    if (display.Left > 0)
                    {
                        g.FillRectangle(brush, new Rectangle(0, display.Top, display.Left, Height - display.Top));
                    }

                    // Right border area
                    if (display.Right < Width)
                    {
                        g.FillRectangle(brush, new Rectangle(display.Right, display.Top, Width - display.Right, Height - display.Top));
                    }

                    // Bottom border area
                    if (display.Bottom < Height)
                    {
                        g.FillRectangle(brush, new Rectangle(0, display.Bottom, Width, Height - display.Bottom));
                    }

                    // Line between tabs and page
                    var topY = Math.Max(0, display.Top - thickness);
                    g.FillRectangle(brush, new Rectangle(0, topY, Width, thickness));
                }
                catch
                {
                    // If masking fails, keep default rendering.
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
    }
}
