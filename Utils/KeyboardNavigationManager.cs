using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ServiceManager.Utils
{
    internal sealed class KeyboardNavigationManager : IMessageFilter, IDisposable
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        internal sealed class NavItem
        {
            public NavItem(Func<Control?> getFocusControl)
            {
                GetFocusControl = getFocusControl ?? throw new ArgumentNullException(nameof(getFocusControl));
            }

            public Func<Control?> GetFocusControl { get; }
            public Func<bool>? IsActive { get; init; }
            public Func<Keys, bool>? HandleArrow { get; init; }
            public Func<bool>? HandleEnter { get; init; }
            public bool LockOnFocus { get; init; }
            public bool UnlockOnEnter { get; init; }
            public List<Control> HoverAnchors { get; } = new();
        }

        private readonly Form _form;
        private readonly List<NavItem> _items = new();

        private NavItem? _lastHoveredItem;
        private bool _installed;

        public KeyboardNavigationManager(Form form)
        {
            _form = form ?? throw new ArgumentNullException(nameof(form));
            Install();

            _form.FormClosed += (_, __) => Dispose();
            _form.Disposed += (_, __) => Dispose();
        }

        public NavItem Register(
            Func<Control?> getFocusControl,
            IEnumerable<Control> hoverAnchors,
            Func<bool>? isActive = null,
            Func<Keys, bool>? handleArrow = null,
            Func<bool>? handleEnter = null,
            bool lockOnFocus = false,
            bool unlockOnEnter = false)
        {
            if (getFocusControl == null) throw new ArgumentNullException(nameof(getFocusControl));

            var item = new NavItem(getFocusControl)
            {
                IsActive = isActive,
                HandleArrow = handleArrow,
                HandleEnter = handleEnter,
                LockOnFocus = lockOnFocus,
                UnlockOnEnter = unlockOnEnter
            };

            foreach (var anchor in hoverAnchors)
            {
                if (anchor == null) continue;
                item.HoverAnchors.Add(anchor);
                AttachHoverTracking(item, anchor);
            }

            _items.Add(item);
            return item;
        }

        public NavItem Register(
            Control focusControl,
            Func<bool>? isActive = null,
            Func<Keys, bool>? handleArrow = null,
            Func<bool>? handleEnter = null,
            bool lockOnFocus = false,
            bool unlockOnEnter = false,
            params Control[] hoverAnchors)
        {
            if (focusControl == null) throw new ArgumentNullException(nameof(focusControl));

            var anchors = new List<Control>();
            if (hoverAnchors != null && hoverAnchors.Length > 0)
            {
                anchors.AddRange(hoverAnchors);
            }
            else
            {
                anchors.Add(focusControl);
            }

            return Register(
                getFocusControl: () => focusControl,
                hoverAnchors: anchors,
                isActive: isActive,
                handleArrow: handleArrow,
                handleEnter: handleEnter,
                lockOnFocus: lockOnFocus,
                unlockOnEnter: unlockOnEnter);
        }

        private void AttachHoverTracking(NavItem item, Control anchor)
        {
            void mark(object? s, EventArgs e)
            {
                if (!_form.IsDisposed)
                {
                    _lastHoveredItem = item;
                }
            }

            anchor.MouseEnter += mark;
            anchor.MouseMove += (_, __) => mark(anchor, EventArgs.Empty);
        }

        private void Install()
        {
            if (_installed)
            {
                return;
            }

            Application.AddMessageFilter(this);
            _installed = true;
        }

        public void Dispose()
        {
            if (_installed)
            {
                try { Application.RemoveMessageFilter(this); } catch { }
                _installed = false;
            }
        }

        public bool PreFilterMessage(ref Message m)
        {
            const int WM_KEYDOWN = 0x0100;
            const int WM_SYSKEYDOWN = 0x0104;

            if (m.Msg != WM_KEYDOWN && m.Msg != WM_SYSKEYDOWN)
            {
                return false;
            }

            if (_form.IsDisposed || !_form.Visible)
            {
                return false;
            }

            // Only act for the currently active form.
            if (Form.ActiveForm != _form)
            {
                return false;
            }

            var keyData = (Keys)(int)m.WParam;
            var shift = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;

            var focused = GetFocusedControl();

            if (keyData == Keys.Tab)
            {
                if (MoveFocusByTab(shift))
                {
                    return true;
                }

                return false;
            }

            if (keyData == Keys.Enter)
            {
                // For dropdowns: Enter opens it; while open the dropdown consumes arrows.
                if (focused is ComboBox combo)
                {
                    if (!combo.DroppedDown)
                    {
                        try { combo.DroppedDown = true; } catch { }
                        return true;
                    }

                    // Let the combo handle Enter when already dropped down.
                    return false;
                }

                // Allow nav items to claim Enter (important for tab-like buttons when AcceptButton is set).
                var currentItem = GetCurrentItemFromFocusOrHover();
                if (currentItem?.HandleEnter != null)
                {
                    try
                    {
                        if (currentItem.HandleEnter())
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }
            }

            if (IsArrowKey(keyData))
            {
                // If the currently focused control can *meaningfully* consume this arrow key,
                // do not hijack it for global navigation.
                if (focused != null && ControlConsumesArrowKey(focused, keyData))
                {
                    return false;
                }

                var item = GetCurrentItemFromFocusOrHover();
                if (item == null)
                {
                    return false;
                }

                var focusControl = item.GetFocusControl();
                if (focusControl != null && focusControl.CanFocus && !focusControl.Focused)
                {
                    try { focusControl.Focus(); } catch { }
                }

                if (item.HandleArrow != null)
                {
                    if (item.HandleArrow(keyData))
                    {
                        return true;
                    }
                }

                // If the element didn't consume Up/Down, treat them like Tab traversal.
                if (keyData == Keys.Down || keyData == Keys.PageDown)
                {
                    return MoveFocusByTab(shift: false);
                }

                if (keyData == Keys.Up || keyData == Keys.PageUp)
                {
                    return MoveFocusByTab(shift: true);
                }
            }

            return false;
        }

        private static bool IsArrowKey(Keys key)
        {
            return key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right ||
                   key == Keys.PageUp || key == Keys.PageDown;
        }

        private static bool ControlConsumesArrowKey(Control focused, Keys keyData)
        {
            try
            {
                // Text input
                if (focused is TextBoxBase text)
                {
                    if (keyData == Keys.Left || keyData == Keys.Right)
                    {
                        return true;
                    }

                    if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.PageUp || keyData == Keys.PageDown)
                    {
                        // Single-line textboxes don't meaningfully use Up/Down for navigation.
                        return text.Multiline;
                    }
                }

                // Dropdowns: only consume arrows while open.
                if (focused is ComboBox combo)
                {
                    if (combo.DroppedDown)
                    {
                        return true;
                    }

                    // When closed, let Up/Down act as global navigation.
                    if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.PageUp || keyData == Keys.PageDown)
                    {
                        return false;
                    }

                    // Don't globally hijack left/right while a combo is focused.
                    return true;
                }

                // Lists/grids generally use arrows for selection/navigation.
                if (focused is ListView || focused is ListControl || focused is DataGridView)
                {
                    if (keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Left || keyData == Keys.Right ||
                        keyData == Keys.PageUp || keyData == Keys.PageDown)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // ignore and assume not consumed
            }

            return false;
        }

        private bool MoveFocusByTab(bool shift)
        {
            var current = GetCurrentItemFromFocusOrHover();
            var activeItems = GetActiveItems();
            if (activeItems.Count == 0)
            {
                return false;
            }

            var index = current != null ? activeItems.IndexOf(current) : -1;
            if (index < 0)
            {
                index = shift ? 0 : -1;
            }

            for (var i = 1; i <= activeItems.Count; i++)
            {
                var nextIndex = shift ? index - i : index + i;
                while (nextIndex < 0) nextIndex += activeItems.Count;
                nextIndex %= activeItems.Count;

                var item = activeItems[nextIndex];
                var focus = item.GetFocusControl();
                if (focus == null || focus.IsDisposed || !focus.Visible || !focus.Enabled)
                {
                    continue;
                }

                try { focus.Focus(); } catch { }

                return true;
            }

            return false;
        }

        private List<NavItem> GetActiveItems()
        {
            var result = new List<NavItem>();
            foreach (var item in _items)
            {
                try
                {
                    if (item.IsActive != null && !item.IsActive())
                    {
                        continue;
                    }

                    var focus = item.GetFocusControl();
                    if (focus == null || focus.IsDisposed || !focus.Visible || !focus.Enabled)
                    {
                        continue;
                    }

                    result.Add(item);
                }
                catch
                {
                    // ignore broken predicates
                }
            }

            return result;
        }

        private NavItem? GetCurrentItemFromFocusOrHover()
        {
            var focused = GetFocusedControl();
            if (focused != null)
            {
                foreach (var item in _items)
                {
                    var focusControl = item.GetFocusControl();
                    if (focusControl == null)
                    {
                        continue;
                    }

                    if (IsWithin(focused, focusControl))
                    {
                        return item;
                    }
                }
            }

            if (_lastHoveredItem != null)
            {
                try
                {
                    if (_lastHoveredItem.IsActive != null && !_lastHoveredItem.IsActive())
                    {
                        return null;
                    }

                    var focus = _lastHoveredItem.GetFocusControl();
                    if (focus == null || focus.IsDisposed || !focus.Visible || !focus.Enabled)
                    {
                        return null;
                    }

                    return _lastHoveredItem;
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        private static bool IsWithin(Control child, Control ancestor)
        {
            var c = child;
            while (c != null)
            {
                if (c == ancestor)
                {
                    return true;
                }

                c = c.Parent;
            }

            return false;
        }

        private Control? GetFocusedControl()
        {
            // Form.ActiveControl does not reliably return the deepest focused control
            // when controls are nested inside Panels (Panels are not ContainerControl).
            // Use Win32 GetFocus() first, then fall back to scanning the control tree.
            try
            {
                var handle = GetFocus();
                if (handle != IntPtr.Zero)
                {
                    var fromHandle = Control.FromHandle(handle);
                    if (fromHandle != null && !fromHandle.IsDisposed && fromHandle.FindForm() == _form)
                    {
                        return fromHandle;
                    }
                }
            }
            catch
            {
                // ignore
            }

            return FindFocusedDescendant(_form);
        }

        private static Control? FindFocusedDescendant(Control root)
        {
            try
            {
                if (root.Focused)
                {
                    return root;
                }

                foreach (Control child in root.Controls)
                {
                    if (!child.Visible)
                    {
                        continue;
                    }

                    var focused = FindFocusedDescendant(child);
                    if (focused != null)
                    {
                        return focused;
                    }
                }
            }
            catch
            {
                // ignore
            }

            return null;
        }
    }
}
