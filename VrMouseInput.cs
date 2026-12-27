using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class VrMouseInput : NativeWindow, IDisposable
    {
        internal static readonly Keys[] CenterKeys = {
            Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5, Keys.F6, Keys.F7, Keys.F8, Keys.F9, Keys.F10, Keys.F11, Keys.F12,
            Keys.A, Keys.B, Keys.C, Keys.D, Keys.E, Keys.F, Keys.G, Keys.H, Keys.I, Keys.J, Keys.K, Keys.L, Keys.M,
            Keys.N, Keys.O, Keys.P, Keys.Q, Keys.R, Keys.S, Keys.T, Keys.U, Keys.V, Keys.W, Keys.X, Keys.Y, Keys.Z,
            Keys.Insert, Keys.Home, Keys.PageUp, Keys.Delete, Keys.End, Keys.PageDown
        };

        private const string InputName = @"Local\LapDance.OpenXR.Mouse.3";
        private const string PlacementName = @"Local\LapDance.OpenXR.Edits.3";
        private const int MessageInput = 0x00ff, RawInput = 0x10000003, MessageOnly = -3;
        private readonly Preferences preferences;
        private readonly Func<int> layoutVersion;
        private readonly Action commitLayout;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 15 };
        private MemoryMappedFile inputMapping, editsMapping;
        private MemoryMappedViewAccessor input, edits;
        private int sequence, editSequence, gesture, x, y, press, center, lastEdit;
        private int absoluteX, absoluteY;
        private bool active, left, keyDown, dirty, haveAbsolute;
        private IntPtr mouseDevice;
        private uint foregroundPid;
        private bool foregroundSim;
        private Keys lastKey;

        internal bool Registered { get; private set; }

        internal VrMouseInput(Preferences preferences, Func<int> layoutVersion, Action commitLayout)
        {
            this.preferences = preferences;
            this.layoutVersion = layoutVersion;
            this.commitLayout = commitLayout;
            try
            {
                inputMapping = MemoryMappedFile.CreateOrOpen(InputName, 36);
                editsMapping = MemoryMappedFile.CreateOrOpen(PlacementName, 40);
                input = inputMapping.CreateViewAccessor();
                edits = editsMapping.CreateViewAccessor(0, 40, MemoryMappedFileAccess.Read);
                sequence = input.ReadInt32(0) & ~1;
                gesture = unchecked(input.ReadInt32(8) + 1);
                center = input.ReadInt32(32);
                editSequence = edits.ReadInt32(0);
                CreateHandle(new CreateParams { Caption = "Lap Dance VR mouse input", Parent = new IntPtr(MessageOnly) });
                Registered = RegisterMouse(0x100, Handle); // RIDEV_INPUTSINK.
                Publish();
                timer.Tick += Poll;
                timer.Start();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Center()
        {
            center = unchecked(center + 1);
            Publish();
        }

        private void Poll(object sender, EventArgs args)
        {
            SyncModifiers();
            PullPlacement();
            if (dirty && !active && unchecked(Environment.TickCount - lastEdit) >= 250) Commit();
            Publish();
        }

        private void SyncModifiers()
        {
            bool next = IsDown(Keys.ControlKey) && !IsDown(Keys.Menu) && !IsDown(Keys.ShiftKey) &&
                !IsDown(Keys.LWin) && !IsDown(Keys.RWin) && IsSimulatorForeground();
            if (next != active)
            {
                active = next;
                left = haveAbsolute = false;
                x = y = press = 0;
                gesture = unchecked(gesture + 1);
            }
            Keys key = preferences.VrCenterKey;
            bool down = IsDown(key);
            if (active && key == lastKey && down && !keyDown) center = unchecked(center + 1);
            keyDown = down;
            lastKey = key;
        }

        private bool IsSimulatorForeground()
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            if (pid == foregroundPid) return foregroundSim;
            foregroundPid = pid;
            foregroundSim = false;
            if (pid == 0) return false;
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                {
                    string name = process.ProcessName;
                    foregroundSim = name.Equals("iRacingSim64DX11", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("iRacingSim64DX11VR", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            return foregroundSim;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == MessageInput && (active || IsDown(Keys.ControlKey)))
            {
                SyncModifiers();
                if (active)
                {
                    uint size = (uint)Marshal.SizeOf(typeof(MousePacket));
                    MousePacket packet;
                    uint read = GetRawInputData(message.LParam, RawInput, out packet, ref size, HeaderSize);
                    if (read == HeaderSize + 24 && packet.Type == 0) ReadMouse(packet);
                }
            }
            base.WndProc(ref message);
        }

        private void ReadMouse(MousePacket data)
        {
            if ((data.Mode & 1) == 0)
            {
                x = unchecked(x + data.X);
                y = unchecked(y + data.Y);
                haveAbsolute = false;
            }
            else
            {
                bool virtualDesktop = (data.Mode & 2) != 0;
                int px = (int)((long)data.X * GetSystemMetrics(virtualDesktop ? 78 : 0) / 65535);
                int py = (int)((long)data.Y * GetSystemMetrics(virtualDesktop ? 79 : 1) / 65535);
                if (haveAbsolute && mouseDevice == data.Device)
                {
                    x = unchecked(x + px - absoluteX);
                    y = unchecked(y + py - absoluteY);
                }
                mouseDevice = data.Device;
                absoluteX = px;
                absoluteY = py;
                haveAbsolute = true;
            }
            if ((data.Buttons & 1) != 0) { left = true; press = unchecked(press + 1); }
            if ((data.Buttons & 2) != 0) left = false;
            Publish();
        }

        private void Publish()
        {
            sequence = unchecked(sequence + 2);
            input.Write(0, sequence | 1);
            Thread.MemoryBarrier();
            input.Write(4, Environment.TickCount | 1);
            input.Write(8, gesture);
            input.Write(12, active ? 1 : 0);
            input.Write(16, x);
            input.Write(20, y);
            input.Write(24, press);
            input.Write(28, left ? 1 : 0);
            input.Write(32, center);
            Thread.MemoryBarrier();
            input.Write(0, sequence);
        }

        private void PullPlacement()
        {
            int version = edits.ReadInt32(0);
            if ((version & 1) != 0 || version == editSequence) return;
            Thread.MemoryBarrier();
            int revision = edits.ReadInt32(4);
            VrPanelPlacement hud = ReadPlacement(8);
            VrPanelPlacement window = ReadPlacement(24);
            Thread.MemoryBarrier();
            if (edits.ReadInt32(0) != version || revision != layoutVersion()) return;
            editSequence = version;
            preferences.VrHud = hud;
            preferences.VrWindow = window;
            lastEdit = Environment.TickCount;
            dirty = true;
        }

        private VrPanelPlacement ReadPlacement(int offset)
        {
            return new VrPanelPlacement(edits.ReadSingle(offset), edits.ReadSingle(offset + 4),
                edits.ReadSingle(offset + 8), edits.ReadSingle(offset + 12));
        }

        private void Commit()
        {
            preferences.Save();
            commitLayout();
            dirty = false;
        }

        public void Dispose()
        {
            timer.Dispose();
            if (edits != null)
            {
                PullPlacement();
                if (dirty) Commit();
                edits.Dispose();
            }
            if (input != null) { input.Write(4, 0); input.Dispose(); }
            if (editsMapping != null) editsMapping.Dispose();
            if (inputMapping != null) inputMapping.Dispose();
            if (Registered) RegisterMouse(0x1, IntPtr.Zero); // RIDEV_REMOVE.
            if (Handle != IntPtr.Zero) DestroyHandle();
        }

        private static bool RegisterMouse(uint flags, IntPtr target)
        {
            var device = new RawDevice { Page = 1, Usage = 2, Flags = flags, Target = target };
            return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf(typeof(RawDevice)));
        }

        private static bool IsDown(Keys key) { return GetAsyncKeyState((int)key) < 0; }
        private static readonly uint HeaderSize = (uint)(8 + 2 * IntPtr.Size);
        [StructLayout(LayoutKind.Sequential)]
        private struct RawDevice { internal ushort Page, Usage; internal uint Flags; internal IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MousePacket
        {
            internal uint Type, Size;
            internal IntPtr Device, Parameter;
            internal ushort Mode, Padding, Buttons;
            internal ushort ButtonData;
            internal uint RawButtons;
            internal int X, Y;
            internal uint Extra;
        }
        [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref RawDevice device, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, out MousePacket data, ref uint size, uint headerSize);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    }
}
