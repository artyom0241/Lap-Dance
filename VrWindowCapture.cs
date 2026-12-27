using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace LapDance
{
    internal enum CaptureState { Off, Starting, Live, Waiting, Closed, Failed }

    internal sealed class WindowTarget
    {
        internal readonly IntPtr Handle;
        internal readonly uint ProcessId;
        private readonly string title;

        private WindowTarget(IntPtr handle, uint processId, string title)
        {
            Handle = handle; ProcessId = processId; this.title = title;
        }

        public override string ToString() { return title; }

        private delegate bool Enumerate(IntPtr window, IntPtr context);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Enumerate callback, IntPtr context);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();

        internal static List<WindowTarget> OpenWindows()
        {
            var windows = new List<WindowTarget>();
            uint ours = GetCurrentProcessId();
            IntPtr shell = GetShellWindow();
            var caption = new StringBuilder(1024);
            EnumWindows(delegate(IntPtr candidate, IntPtr unused) {
                uint pid;
                int cloaked;
                if (candidate == shell || !IsWindowVisible(candidate) ||
                    GetWindowThreadProcessId(candidate, out pid) == 0 || pid == ours ||
                    (DwmGetWindowAttribute(candidate, 14, out cloaked, 4) == 0 && cloaked != 0)) return true;
                caption.Clear();
                if (GetWindowText(candidate, caption, caption.Capacity) == 0) return true;
                string title = caption.ToString().Trim();
                if (title.Length != 0) windows.Add(new WindowTarget(candidate, pid, title));
                return true;
            }, IntPtr.Zero);
            windows.Sort((first, second) => StringComparer.CurrentCultureIgnoreCase.Compare(first.title, second.title));
            return windows;
        }
    }

    internal sealed class NativeWindowCapture : IDisposable
    {
        private const string Resource = "LapDance.WindowCapture";
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr StartCapture(IntPtr handle, uint processId);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int CaptureStatus(IntPtr capture);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StopCapture(IntPtr capture);

        private readonly IntPtr module;
        private readonly StartCapture start;
        private readonly CaptureStatus status;
        private readonly StopCapture stop;
        private IntPtr job;

        internal static bool Available
        {
            get { return Assembly.GetExecutingAssembly().GetManifestResourceInfo(Resource) != null; }
        }
        internal CaptureState State
        {
            get { return job == IntPtr.Zero ? CaptureState.Off : (CaptureState)status(job); }
        }

        internal NativeWindowCapture()
        {
            string path = OpenXrOverlay.InstallBinary(Resource, "LapDance.WindowCapture.dll");
            module = LoadLibraryEx(path, IntPtr.Zero, 0x900); // Local DLL directory and System32 only.
            if (module == IntPtr.Zero) throw new IOException("Could not load Windows Graphics Capture.", new Win32Exception());
            try
            {
                start = (StartCapture)Function("LapDanceCaptureStart", typeof(StartCapture));
                status = (CaptureStatus)Function("LapDanceCaptureStatus", typeof(CaptureStatus));
                stop = (StopCapture)Function("LapDanceCaptureStop", typeof(StopCapture));
            }
            catch { FreeLibrary(module); throw; }
        }

        private Delegate Function(string name, Type signature)
        {
            IntPtr address = GetProcAddress(module, name);
            if (address == IntPtr.Zero) throw new IOException("Windows Graphics Capture component mismatch.");
            return Marshal.GetDelegateForFunctionPointer(address, signature);
        }

        internal void Start(WindowTarget target)
        {
            Stop();
            job = start(target.Handle, target.ProcessId);
            if (job == IntPtr.Zero) throw new IOException("Could not start capturing this window.");
        }

        internal void Stop()
        {
            if (job == IntPtr.Zero) return;
            stop(job);
            job = IntPtr.Zero;
        }

        public void Dispose()
        {
            Stop();
            FreeLibrary(module);
        }
    }
}
