using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Mafu
{
    // All state belongs to the WPF dispatcher. A target can only originate in WM_HOTKEY.
    public sealed class WindowBridge : IDisposable
    {
        private const int HotkeyId = 0x4D46, WmHotkey = 0x0312;
        private const uint CtrlAltNoRepeat = 0x0002 | 0x0001 | 0x4000;
        private const string Manual = "已复制，请手动粘贴";

        private readonly Window window;
        private readonly HwndSource source;
        private readonly IntPtr handle;
        private readonly Action onHotkey;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch elapsed = new Stopwatch();
        private Target target;
        private Target pending;
        private Action<bool, string> callback;
        private uint clipboardVersion;
        private bool restoring, disposed;

        public bool HotkeyRegistered { get; private set; }
        public string KeyName { get; private set; }
        public bool HasTarget { get { return target != null && target.IsValid(); } }
        public string TargetName { get { return HasTarget ? target.Name : String.Empty; } }

        public WindowBridge(Window window, Action onHotkey)
        {
            this.window = window;
            this.onHotkey = onHotkey;
            handle = new WindowInteropHelper(window).EnsureHandle();
            source = HwndSource.FromHwnd(handle);
            timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher);
            timer.Interval = TimeSpan.FromMilliseconds(20);
            timer.Tick += CheckPaste;
            source.AddHook(OnMessage);
            window.Deactivated += OnDeactivated;
            foreach (char key in "MJKUY")
            {
                if (!RegisterHotKey(handle, HotkeyId, CtrlAltNoRepeat, key)) continue;
                KeyName = key.ToString();
                HotkeyRegistered = true;
                break;
            }
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmHotkey && wParam == (IntPtr)HotkeyId && HotkeyRegistered)
            {
                handled = true;
                if (!disposed && pending == null)
                {
                    IntPtr foreground = GetForegroundWindow();
                    if (foreground != handle)
                        target = Target.Capture(foreground);
                    onHotkey();
                }
            }
            return IntPtr.Zero;
        }

        private void OnDeactivated(object sender, EventArgs args) { ClearTarget(); }

        public void ClearTarget() { target = null; }

        public void Cancel()
        {
            window.Dispatcher.VerifyAccess();
            if (disposed) return;
            Target previous = GetForegroundWindow() == handle ? target : null;
            ClearTarget();
            window.Hide();
            if (previous != null) previous.Restore();
            if (pending != null) Finish(false, Manual);
        }

        public void Commit(string text, bool paste, Action<bool, string> done)
        {
            window.Dispatcher.VerifyAccess();
            if (done == null) throw new ArgumentNullException("done");
            if (disposed || pending != null) { done(false, "当前无法粘贴"); return; }
            if (String.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0)
            {
                done(false, "请输入有效文字");
                return;
            }

            // WPF publishes persistent Unicode text and retries transient clipboard contention.
            try
            {
                Clipboard.SetText(text, TextDataFormat.UnicodeText);
                clipboardVersion = GetClipboardSequenceNumber();
            }
            catch (ExternalException)
            {
                done(false, "剪贴板繁忙，请重试");
                return;
            }

            if (!paste) { done(false, "已复制"); return; }
            if (!HasTarget || GetForegroundWindow() != handle || clipboardVersion == 0)
            {
                ClearTarget();
                done(false, Manual);
                return;
            }
            // Don't paste embedded line breaks or other control characters into applications.
            foreach (char ch in text)
                if (Char.IsControl(ch) || ch == '\u2028' || ch == '\u2029')
                {
                    done(false, "已复制，仅支持单行粘贴");
                    return;
                }

            pending = target;
            callback = done;
            restoring = false;
            elapsed.Restart();
            timer.Start();
        }

        // Wait for the selection shortcut to be released before changing the active window.
        private void CheckPaste(object sender, EventArgs args)
        {
            if (pending == null) return;
            if (GetClipboardSequenceNumber() != clipboardVersion)
            {
                Finish(false, "剪贴板已变化，已取消粘贴");
                return;
            }
            if (elapsed.ElapsedMilliseconds > 900 || !pending.IsValid())
            {
                Finish(false, Manual);
                return;
            }

            IntPtr current = GetForegroundWindow();
            if (!restoring)
            {
                if (current != handle || target != pending)
                {
                    Finish(false, Manual);
                    return;
                }
                if (KeysDown()) return;
                restoring = true;
                ClearTarget();
                window.Hide();
                if (pending == null) return;
                pending.Restore();
                elapsed.Restart();
                return;
            }

            // Activation can be asynchronous. Never chase focus if a third window takes it.
            if (current == IntPtr.Zero || current == handle) return;
            if (current != pending.Hwnd || KeysDown())
            {
                Finish(false, Manual);
                return;
            }
            if (IsIconic(current) || !pending.SameFocus()) return;
            bool sent = pending.IsValid() && GetForegroundWindow() == pending.Hwnd
                && GetClipboardSequenceNumber() == clipboardVersion && SendPaste();
            Finish(sent, sent ? "已发送粘贴快捷键" : Manual);
        }

        private void Finish(bool sent, string status)
        {
            timer.Stop();
            elapsed.Stop();
            pending = null;
            var done = callback;
            callback = null;
            if (done != null) done(sent, status);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            timer.Tick -= CheckPaste;
            pending = target = null;
            callback = null;
            window.Deactivated -= OnDeactivated;
            if (HotkeyRegistered) UnregisterHotKey(handle, HotkeyId);
            HotkeyRegistered = false;
            if (!source.IsDisposed) source.RemoveHook(OnMessage);
        }

        private sealed class Target
        {
            public IntPtr Hwnd;
            public string Name;
            private uint process, thread;
            private IntPtr focus;

            public static Target Capture(IntPtr hwnd)
            {
                if (hwnd == IntPtr.Zero || hwnd == GetShellWindow() || hwnd == GetDesktopWindow())
                    return null;
                uint pid;
                uint tid = GetWindowThreadProcessId(hwnd, out pid);
                if (tid == 0 || pid == GetCurrentProcessId()) return null;
                var result = new Target { Hwnd = hwnd, process = pid, thread = tid };
                result.focus = result.GetFocus();
                try
                {
                    using (var app = Process.GetProcessById((int)pid)) result.Name = app.ProcessName;
                }
                catch (ArgumentException) { return null; }
                catch (InvalidOperationException) { return null; }
                catch (System.ComponentModel.Win32Exception) { return null; }
                if (result.Name.Length > 24) result.Name = result.Name.Substring(0, 23) + "…";
                return result.IsValid() && GetForegroundWindow() == hwnd ? result : null;
            }

            public bool IsValid()
            {
                uint pid;
                return GetWindowThreadProcessId(Hwnd, out pid) == thread && pid == process
                    && IsWindowVisible(Hwnd) && IsWindowEnabled(Hwnd);
            }

            private IntPtr GetFocus()
            {
                var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
                return GetGUIThreadInfo(thread, ref info) ? info.Focus : IntPtr.Zero;
            }

            public bool SameFocus() { return focus == IntPtr.Zero || GetFocus() == focus; }

            public void Restore()
            {
                if (!IsValid()) return;
                if (IsIconic(Hwnd)) ShowWindowAsync(Hwnd, 9); // SW_RESTORE
                if (GetForegroundWindow() != Hwnd) SetForegroundWindow(Hwnd);
            }
        }

        private static readonly int[] HeldKeys = { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0x0D, 'V' };
        private bool KeysDown()
        {
            foreach (int key in HeldKeys)
                if (GetAsyncKeyState(key) < 0) return true;
            return HotkeyRegistered && GetAsyncKeyState(KeyName[0]) < 0;
        }

        private static bool SendPaste()
        {
            const ushort ctrl = 0x11, v = 0x56;
            var keys = new[] { Key(ctrl, false), Key(v, false), Key(v, true), Key(ctrl, true) };
            int size = Marshal.SizeOf(typeof(Input));
            uint sent = SendInput(4, keys, size);
            if (sent == 4) return true;
            // A partial native write should never leave a synthetic modifier held down.
            if (sent == 2) SendInput(2, new[] { keys[2], keys[3] }, size);
            else if (sent == 1 || sent == 3) SendInput(1, new[] { keys[3] }, size);
            return false;
        }

        private static Input Key(ushort vk, bool up)
        {
            var input = new Input { Type = 1 };
            input.Data.Key.VirtualKey = vk;
            input.Data.Key.Flags = up ? 2U : 0U;
            return input;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Input { public uint Type; public InputData Data; }
        // Native INPUT contains a union sized for MOUSEINPUT on both x86 and x64.
        [StructLayout(LayoutKind.Explicit)]
        private struct InputData
        {
            [FieldOffset(0)] public KeyboardInput Key;
            [FieldOffset(0)] public MouseInput Mouse;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey, Scan;
            public uint Flags, Time;
            public UIntPtr Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr Extra;
        }

        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    }
}
