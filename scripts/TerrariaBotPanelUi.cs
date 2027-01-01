using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TerrariaBotPanelUi
{
    public static class Theme
    {
        public static readonly Color Background = Color.FromArgb(241, 245, 249);
        public static readonly Color Surface = Color.White;
        public static readonly Color Border = Color.FromArgb(226, 232, 240);
        public static readonly Color Text = Color.FromArgb(15, 23, 42);
        public static readonly Color Muted = Color.FromArgb(100, 116, 139);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color Danger = Color.FromArgb(220, 38, 38);
        public static readonly Color Success = Color.FromArgb(22, 163, 74);
        public static readonly Color Warning = Color.FromArgb(217, 119, 6);
        public static readonly Color ConsoleBackground = Color.FromArgb(15, 23, 42);
        public static readonly Color ConsoleText = Color.FromArgb(226, 232, 240);

        public static GraphicsPath RoundRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            if (radius <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            if (diameter > bounds.Width) diameter = bounds.Width;
            if (diameter > bounds.Height) diameter = bounds.Height;
            Rectangle arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Blend(Color a, Color b, float amount)
        {
            amount = Math.Max(0f, Math.Min(1f, amount));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * amount),
                (int)(a.R + (b.R - a.R) * amount),
                (int)(a.G + (b.G - a.G) * amount),
                (int)(a.B + (b.B - a.B) * amount));
        }
    }

    public class RoundedPanel : Panel
    {
        private int radius = 14;
        private Color borderColor = Theme.Border;
        private bool drawBorder = true;

        public RoundedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Surface;
        }

        public int Radius
        {
            get { return radius; }
            set { radius = Math.Max(0, value); Invalidate(); }
        }

        public Color BorderColor
        {
            get { return borderColor; }
            set { borderColor = value; Invalidate(); }
        }

        public bool DrawBorder
        {
            get { return drawBorder; }
            set { drawBorder = value; Invalidate(); }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Color fill = (Parent != null) ? Parent.BackColor : Theme.Background;
            if (fill.A < 255) fill = Theme.Background;
            using (SolidBrush brush = new SolidBrush(fill))
            {
                e.Graphics.FillRectangle(brush, ClientRectangle);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (GraphicsPath path = Theme.RoundRect(rect, radius))
            using (SolidBrush fill = new SolidBrush(BackColor))
            {
                g.FillPath(fill, path);
                if (drawBorder)
                {
                    using (Pen pen = new Pen(borderColor, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }
        }
    }

    public class RoundedButton : Button
    {
        private int radius = 10;
        private Color borderColor = Color.Empty;
        private bool hovered;
        private bool pressed;
        private Color baseBackColor = Color.White;

        public RoundedButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            BackColor = Color.White;
            ForeColor = Theme.Text;
            Font = new Font("Segoe UI Semibold", 9.5f);
            Height = 36;
        }

        public int Radius
        {
            get { return radius; }
            set { radius = Math.Max(0, value); Invalidate(); }
        }

        public Color BorderColor
        {
            get { return borderColor; }
            set { borderColor = value; Invalidate(); }
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            baseBackColor = BackColor;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hovered = true;
            baseBackColor = BackColor;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hovered = false;
            pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            pressed = true;
            Invalidate();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            pressed = false;
            Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color parentColor = (Parent != null) ? Parent.BackColor : Theme.Background;
            using (SolidBrush parentBrush = new SolidBrush(parentColor))
            {
                g.FillRectangle(parentBrush, ClientRectangle);
            }

            Color fill;
            Color text;
            Color border;
            if (!Enabled)
            {
                fill = Color.FromArgb(226, 232, 240);
                text = Color.FromArgb(148, 163, 184);
                border = Color.FromArgb(226, 232, 240);
            }
            else
            {
                fill = baseBackColor;
                float luminance = 0.299f * baseBackColor.R + 0.587f * baseBackColor.G + 0.114f * baseBackColor.B;
                if (hovered && !pressed)
                {
                    fill = luminance > 200f
                        ? Theme.Blend(baseBackColor, Color.FromArgb(226, 232, 240), 0.55f)
                        : Theme.Blend(baseBackColor, Color.White, 0.12f);
                }
                if (pressed) fill = Theme.Blend(baseBackColor, Color.Black, 0.12f);
                text = ForeColor;
                border = borderColor;
            }

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (GraphicsPath path = Theme.RoundRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (border != Color.Empty)
                {
                    using (Pen pen = new Pen(border, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }

            Rectangle textRect = new Rectangle(6, 0, Math.Max(0, Width - 12), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues)
            {
                Rectangle focusRect = new Rectangle(3, 3, Math.Max(0, Width - 7), Math.Max(0, Height - 7));
                using (GraphicsPath focusPath = Theme.RoundRect(focusRect, Math.Max(0, radius - 2)))
                using (Pen pen = new Pen(Color.FromArgb(120, Theme.Accent), 1f))
                {
                    g.DrawPath(pen, focusPath);
                }
            }
        }
    }

    public class CardToggle : CheckBox
    {
        private string title = String.Empty;
        private string subtitle = String.Empty;
        private string statusText = String.Empty;
        private int statusState; // 0 = off, 1 = starting, 2 = on
        private Color accentColor = Theme.Accent;
        private bool hovered;
        private static readonly Font TitleFont = new Font("Segoe UI Semibold", 12f);
        private static readonly Font SubtitleFont = new Font("Segoe UI", 9f);
        private static readonly Font StatusFont = new Font("Segoe UI Semibold", 8.5f);

        public CardToggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            Appearance = Appearance.Normal;
            Cursor = Cursors.Hand;
            BackColor = Theme.Surface;
            MinimumSize = new Size(220, 130);
        }

        public string Title
        {
            get { return title; }
            set { title = value ?? String.Empty; Invalidate(); }
        }

        public string Subtitle
        {
            get { return subtitle; }
            set { subtitle = value ?? String.Empty; Invalidate(); }
        }

        public string StatusText
        {
            get { return statusText; }
            set { statusText = value ?? String.Empty; Invalidate(); }
        }

        public int StatusState
        {
            get { return statusState; }
            set { statusState = Math.Max(0, Math.Min(2, value)); Invalidate(); }
        }

        public Color AccentColor
        {
            get { return accentColor; }
            set { accentColor = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            Invalidate();
            base.OnCheckedChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color parentColor = (Parent != null) ? Parent.BackColor : Theme.Background;
            using (SolidBrush parentBrush = new SolidBrush(parentColor))
            {
                g.FillRectangle(parentBrush, ClientRectangle);
            }

            Rectangle card = new Rectangle(0, 0, Width - 1, Height - 1);
            if (card.Width <= 0 || card.Height <= 0) return;

            bool active = Enabled && (statusState == 2 || statusState == 1);
            Color fill = Theme.Surface;
            if (Enabled && hovered) fill = Color.FromArgb(248, 250, 252);
            if (!Enabled) fill = Color.FromArgb(248, 250, 252);

            Color border = Theme.Border;
            if (Enabled && (hovered || Focused)) border = accentColor;
            else if (active) border = Theme.Blend(accentColor, Color.White, 0.45f);

            using (GraphicsPath path = Theme.RoundRect(card, 14))
            using (SolidBrush fillBrush = new SolidBrush(fill))
            {
                g.FillPath(fillBrush, path);
                using (Pen pen = new Pen(border, active ? 1.6f : 1f))
                {
                    g.DrawPath(pen, path);
                }
            }

            // Left accent bar
            Rectangle bar = new Rectangle(1, 14, 4, Math.Max(0, Height - 29));
            using (GraphicsPath barPath = Theme.RoundRect(bar, 2))
            using (SolidBrush barBrush = new SolidBrush(Enabled ? accentColor : Color.FromArgb(203, 213, 225)))
            {
                g.FillPath(barBrush, barPath);
            }

            Color titleColor = Enabled ? Theme.Text : Theme.Muted;
            TextRenderer.DrawText(g, title, TitleFont, new Rectangle(20, 15, Math.Max(0, Width - 96), 26),
                titleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, subtitle, SubtitleFont, new Rectangle(20, 41, Math.Max(0, Width - 40), 34),
                Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Toggle switch
            int sw = 48;
            int sh = 26;
            Rectangle track = new Rectangle(Width - 18 - sw, 18, sw, sh);
            Color trackColor = Color.FromArgb(203, 213, 225);
            if (!Enabled) trackColor = Color.FromArgb(226, 232, 240);
            else if (statusState == 2) trackColor = accentColor;
            else if (statusState == 1) trackColor = Color.FromArgb(245, 158, 11);

            using (GraphicsPath trackPath = Theme.RoundRect(track, sh / 2))
            using (SolidBrush trackBrush = new SolidBrush(trackColor))
            {
                g.FillPath(trackBrush, trackPath);
            }
            int knobSize = sh - 6;
            int knobX = (statusState == 0) ? track.X + 3 : track.Right - knobSize - 3;
            Rectangle knob = new Rectangle(knobX, track.Y + 3, knobSize, knobSize);
            using (SolidBrush knobBrush = new SolidBrush(Enabled ? Color.White : Color.FromArgb(241, 245, 249)))
            {
                g.FillEllipse(knobBrush, knob);
            }

            // Status pill
            Color pillBack = Color.FromArgb(241, 245, 249);
            Color pillText = Color.FromArgb(71, 85, 105);
            Color dotColor = Color.FromArgb(148, 163, 184);
            if (Enabled)
            {
                if (statusState == 2)
                {
                    pillBack = Color.FromArgb(220, 252, 231);
                    pillText = Color.FromArgb(21, 128, 61);
                    dotColor = Color.FromArgb(22, 163, 74);
                }
                else if (statusState == 1)
                {
                    pillBack = Color.FromArgb(254, 243, 199);
                    pillText = Color.FromArgb(180, 83, 9);
                    dotColor = Color.FromArgb(217, 119, 6);
                }
            }
            string pillLabel = String.IsNullOrEmpty(statusText) ? "Выключен" : statusText;
            Size textSize = TextRenderer.MeasureText(pillLabel, StatusFont);
            int pillHeight = 26;
            int pillWidth = Math.Min(Math.Max(0, Width - 40), textSize.Width + 34);
            Rectangle pill = new Rectangle(20, Height - pillHeight - 16, pillWidth, pillHeight);
            using (GraphicsPath pillPath = Theme.RoundRect(pill, pillHeight / 2))
            using (SolidBrush pillBrush = new SolidBrush(pillBack))
            {
                g.FillPath(pillBrush, pillPath);
            }
            using (SolidBrush dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, pill.X + 11, pill.Y + (pillHeight - 8) / 2, 8, 8);
            }
            TextRenderer.DrawText(g, pillLabel, StatusFont,
                new Rectangle(pill.X + 24, pill.Y, Math.Max(0, pill.Width - 28), pillHeight),
                pillText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (Focused && ShowFocusCues)
            {
                Rectangle focusRect = new Rectangle(4, 4, Math.Max(0, Width - 9), Math.Max(0, Height - 9));
                using (GraphicsPath focusPath = Theme.RoundRect(focusRect, 11))
                using (Pen pen = new Pen(Color.FromArgb(120, accentColor), 1f))
                {
                    g.DrawPath(pen, focusPath);
                }
            }
        }
    }

    public class StatusChip : Control
    {
        private Color dotColor = Color.FromArgb(148, 163, 184);
        private Color chipBackColor = Color.FromArgb(30, 41, 59);

        public StatusChip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Font = new Font("Segoe UI Semibold", 9f);
            ForeColor = Color.FromArgb(226, 232, 240);
            BackColor = Color.Transparent;
            Height = 30;
            Width = 120;
        }

        public Color DotColor
        {
            get { return dotColor; }
            set { dotColor = value; Invalidate(); }
        }

        public Color ChipBackColor
        {
            get { return chipBackColor; }
            set { chipBackColor = value; Invalidate(); }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            UpdateSize();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            UpdateSize();
        }

        private void UpdateSize()
        {
            if (String.IsNullOrEmpty(Text)) return;
            Size measured = TextRenderer.MeasureText(Text, Font);
            int newWidth = measured.Width + 34;
            if (Width != newWidth) Width = newWidth;
            Height = 30;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (GraphicsPath path = Theme.RoundRect(rect, Height / 2))
            using (SolidBrush brush = new SolidBrush(chipBackColor))
            {
                g.FillPath(brush, path);
            }
            using (SolidBrush dot = new SolidBrush(dotColor))
            {
                g.FillEllipse(dot, 12, (Height - 8) / 2, 8, 8);
            }
            TextRenderer.DrawText(g, Text, Font,
                new Rectangle(25, 0, Math.Max(0, Width - 33), Height), ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
