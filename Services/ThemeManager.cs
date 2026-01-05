using System;
using System.Drawing;
using System.Windows.Forms;

namespace ServiceManager.Services
{
    public enum AppTheme
    {
        Light,
        Dark
    }
    
    /// <summary>
    /// Manages application theme (Light/Dark mode)
    /// </summary>
    public static class ThemeManager
    {
        private static AppTheme _currentTheme = AppTheme.Light;
        
        public static AppTheme CurrentTheme => _currentTheme;
        
        public static event EventHandler? ThemeChanged;
        
        // Light theme colors - High contrast, professional
        public static class Light
        {
            public static Color Background = Color.FromArgb(245, 246, 250);
            public static Color Surface = Color.White;
            public static Color ToolbarBackground = Color.FromArgb(255, 255, 255);
            public static Color PrimaryText = Color.FromArgb(17, 24, 39);
            public static Color SecondaryText = Color.FromArgb(107, 114, 128);
            public static Color AccentBlue = Color.FromArgb(37, 99, 235);
            public static Color SuccessGreen = Color.FromArgb(22, 163, 74);
            public static Color ErrorRed = Color.FromArgb(220, 38, 38);
            public static Color Border = Color.FromArgb(229, 231, 235);
            public static Color StatusGood = Color.FromArgb(16, 185, 129);
            public static Color HoverBackground = Color.FromArgb(243, 244, 246);
        }
        
        // Dark theme colors - High contrast
        public static class Dark
        {
            public static Color Background = Color.FromArgb(17, 24, 39);
            public static Color Surface = Color.FromArgb(31, 41, 55);
            public static Color ToolbarBackground = Color.FromArgb(31, 41, 55);
            public static Color PrimaryText = Color.FromArgb(243, 244, 246);
            public static Color SecondaryText = Color.FromArgb(156, 163, 175);
            public static Color AccentBlue = Color.FromArgb(96, 165, 250);
            public static Color SuccessGreen = Color.FromArgb(52, 211, 153);
            public static Color ErrorRed = Color.FromArgb(248, 113, 113);
            public static Color Border = Color.FromArgb(55, 65, 81);
            public static Color StatusGood = Color.FromArgb(16, 185, 129);
            public static Color HoverBackground = Color.FromArgb(55, 65, 81);
        }
        
        public static Color GetBackgroundColor() => _currentTheme == AppTheme.Light ? Light.Background : Dark.Background;
        public static Color GetSurfaceColor() => _currentTheme == AppTheme.Light ? Light.Surface : Dark.Surface;
        public static Color GetToolbarBackground() => _currentTheme == AppTheme.Light ? Light.ToolbarBackground : Dark.ToolbarBackground;
        public static Color GetPrimaryTextColor() => _currentTheme == AppTheme.Light ? Light.PrimaryText : Dark.PrimaryText;
        public static Color GetSecondaryTextColor() => _currentTheme == AppTheme.Light ? Light.SecondaryText : Dark.SecondaryText;
        public static Color GetAccentBlue() => _currentTheme == AppTheme.Light ? Light.AccentBlue : Dark.AccentBlue;
        public static Color GetSuccessGreen() => _currentTheme == AppTheme.Light ? Light.SuccessGreen : Dark.SuccessGreen;
        public static Color GetErrorRed() => _currentTheme == AppTheme.Light ? Light.ErrorRed : Dark.ErrorRed;
        public static Color GetBorderColor() => _currentTheme == AppTheme.Light ? Light.Border : Dark.Border;
        public static Color GetStatusGood() => _currentTheme == AppTheme.Light ? Light.StatusGood : Dark.StatusGood;
        public static Color GetHoverBackground() => _currentTheme == AppTheme.Light ? Light.HoverBackground : Dark.HoverBackground;
        
        public static void SetTheme(AppTheme theme)
        {
            if (_currentTheme != theme)
            {
                _currentTheme = theme;
                ThemeChanged?.Invoke(null, EventArgs.Empty);
            }
        }
        
        public static void ToggleTheme()
        {
            SetTheme(_currentTheme == AppTheme.Light ? AppTheme.Dark : AppTheme.Light);
        }
        
        /// <summary>
        /// Apply theme to a form and all its controls recursively
        /// </summary>
        public static void ApplyTheme(Control control)
        {
            if (control is Form form)
            {
                form.BackColor = GetBackgroundColor();
            }
            else if (control is ToolStrip toolStrip)
            {
                toolStrip.BackColor = GetToolbarBackground();
                toolStrip.ForeColor = GetPrimaryTextColor();
                foreach (ToolStripItem item in toolStrip.Items)
                {
                    if (item is ToolStripButton btn && btn.Text.Contains("Install"))
                    {
                        // Keep install button special styling
                        btn.BackColor = GetAccentBlue();
                        btn.ForeColor = Color.White;
                    }
                    else if (item is ToolStripButton || item is ToolStripLabel)
                    {
                        item.BackColor = GetToolbarBackground();
                        item.ForeColor = GetPrimaryTextColor();
                    }
                }
            }
            else if (control is StatusStrip statusStrip)
            {
                statusStrip.BackColor = GetToolbarBackground();
                foreach (ToolStripItem item in statusStrip.Items)
                {
                    item.BackColor = GetToolbarBackground();
                    item.ForeColor = GetPrimaryTextColor();
                }
            }
            else if (control is ListView listView)
            {
                listView.BackColor = GetSurfaceColor();
                listView.ForeColor = GetPrimaryTextColor();
            }
            else if (control is Panel || control is GroupBox)
            {
                control.BackColor = GetToolbarBackground();
                control.ForeColor = GetPrimaryTextColor();
            }
            else if (control is Label || control is CheckBox)
            {
                control.ForeColor = GetPrimaryTextColor();
            }
            else if (control is TextBox textBox)
            {
                textBox.BackColor = GetSurfaceColor();
                textBox.ForeColor = GetPrimaryTextColor();
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            else if (control is ComboBox comboBox)
            {
                comboBox.BackColor = GetSurfaceColor();
                comboBox.ForeColor = GetPrimaryTextColor();
                comboBox.FlatStyle = FlatStyle.Flat;
            }
            else if (control is Button button)
            {
                // Don't override special button colors (success green, accent blue)
                if (button.BackColor == Color.Empty || 
                    button.BackColor == SystemColors.Control ||
                    button.BackColor == Color.White)
                {
                    button.BackColor = GetSurfaceColor();
                }
                if (button.ForeColor == Color.Empty || button.ForeColor == SystemColors.ControlText)
                {
                    button.ForeColor = GetPrimaryTextColor();
                }
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = GetBorderColor();
                button.FlatAppearance.BorderSize = 1;
            }
            else if (control is TabControl tabControl)
            {
                tabControl.BackColor = GetBackgroundColor();
                tabControl.ForeColor = GetPrimaryTextColor();
            }
            else if (control is TabPage tabPage)
            {
                tabPage.BackColor = GetBackgroundColor();
                tabPage.ForeColor = GetPrimaryTextColor();
            }
            
            // Recursively apply to child controls
            foreach (Control child in control.Controls)
            {
                ApplyTheme(child);
            }
        }
    }
}
