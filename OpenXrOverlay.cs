using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LapDance
{
    internal struct VrPanelPlacement
    {
        internal static readonly VrPanelPlacement HudDefault = new VrPanelPlacement(.31f, -.25f, 1.22f, .45f);
        internal static readonly VrPanelPlacement WindowDefault = new VrPanelPlacement(-.50f, .02f, 1.35f, .76f);
        internal readonly float X, Y, Distance, Width;

        internal VrPanelPlacement(float x, float y, float distance, float width)
        {
            X = x; Y = y; Distance = distance; Width = width;
        }

        internal static bool TryParse(string value, out VrPanelPlacement placement)
        {
            placement = default(VrPanelPlacement);
            string[] fields = value.Split(',');
            float x, y, distance, width;
            if (fields.Length != 4 || !Read(fields[0], -3, 3, out x) || !Read(fields[1], -2, 2, out y) ||
                !Read(fields[2], .45f, 4, out distance) || !Read(fields[3], .15f, 2.5f, out width)) return false;
            placement = new VrPanelPlacement(x, y, distance, width);
            return true;
        }

        private static bool Read(string text, float min, float max, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                value >= min && value <= max;
        }

        internal string Serialize()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:0.00},{1:0.00},{2:0.00},{3:0.00}", X, Y, Distance, Width);
        }

        internal void Write(MemoryMappedViewAccessor view, int offset)
        {
            view.Write(offset, X);
            view.Write(offset + 4, Y);
            view.Write(offset + 8, Distance);
            view.Write(offset + 12, Width);
        }
    }

    internal sealed class OpenXrOverlay : IDisposable
    {
        private const string NativeResource = "LapDance.OpenXR";
        private const string SurfaceName = @"Local\LapDance.OpenXR.Surface.3";
        private const string LayoutName = @"Local\LapDance.OpenXR.Layout.3";
        // Keep the same publisher lock across layer upgrades.
        private const string PublisherName = @"Local\LapDance.OpenXR.Surface.2.Publisher";
        private const string LayerKey = @"SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit";
        private const int MaxWidth = 1152, MaxHeight = 704, HeaderBytes = 16, Density = 2;
        private readonly OverlayPainter painter = new OverlayPainter();
        private Mutex publisher;
        private MemoryMappedFile surface;
        private MemoryMappedViewAccessor view;
        private MemoryMappedFile layoutMap;
        private MemoryMappedViewAccessor layout;
        private Bitmap bitmap;
        private byte[] buffer;
        private string registration;
        private NativeWindowCapture windowCapture;
        private VrMouseInput mouse;
        private bool ownsPublisher, hasFrame, visible;
        private int sequence, layoutSequence, anchor;
        internal CaptureState WindowState { get { return windowCapture == null ? CaptureState.Off : windowCapture.State; } }

        internal static bool Available
        {
            get
            {
                return Environment.Is64BitOperatingSystem &&
                    Assembly.GetExecutingAssembly().GetManifestResourceInfo(NativeResource) != null;
            }
        }

        internal OpenXrOverlay() : this(VrPanelPlacement.HudDefault, VrPanelPlacement.WindowDefault) { }

        internal OpenXrOverlay(VrPanelPlacement hud, VrPanelPlacement window)
        {
            try
            {
                if (!Available) throw new IOException("OpenXR component not included.");
                publisher = new Mutex(false, PublisherName);
                try { ownsPublisher = publisher.WaitOne(0); }
                catch (AbandonedMutexException) { ownsPublisher = true; }
                if (!ownsPublisher) throw new IOException("Another Lap Dance instance is publishing to OpenXR.");

                surface = MemoryMappedFile.CreateOrOpen(SurfaceName, HeaderBytes + MaxWidth * MaxHeight * 4);
                view = surface.CreateViewAccessor();
                sequence = view.ReadInt32(0) & ~1;
                view.Write(4, 0);
                layoutMap = MemoryMappedFile.CreateOrOpen(LayoutName, 40);
                layout = layoutMap.CreateViewAccessor();
                layoutSequence = layout.ReadInt32(0) & ~1;
                anchor = layout.ReadInt32(4);
                anchor = unchecked(anchor + 1);
                PositionPanels(hud, window);
                string manifest = PrepareLayer();
                using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (var layers = root.CreateSubKey(LayerKey))
                    layers.SetValue(manifest, 0, RegistryValueKind.DWord);
                registration = manifest;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void PositionPanels(VrPanelPlacement hud, VrPanelPlacement window)
        {
            layoutSequence = unchecked(layoutSequence + 2);
            layout.Write(0, layoutSequence | 1);
            Thread.MemoryBarrier();
            layout.Write(4, anchor);
            hud.Write(layout, 8);
            window.Write(layout, 24);
            Thread.MemoryBarrier();
            layout.Write(0, layoutSequence);
        }

        internal bool MouseAvailable { get { return mouse != null && mouse.Registered; } }

        internal void StartMouse(Preferences preferences)
        {
            mouse = new VrMouseInput(preferences, () => layoutSequence,
                () => PositionPanels(preferences.VrHud, preferences.VrWindow));
        }

        internal void CenterPanels()
        {
            if (mouse != null) mouse.Center();
        }

        internal void CaptureWindow(WindowTarget target)
        {
            if (windowCapture == null) windowCapture = new NativeWindowCapture();
            windowCapture.Start(target);
        }

        internal void StopWindow()
        {
            if (windowCapture != null) windowCapture.Stop();
        }

        internal void Present(OverlaySnapshot state)
        {
            Size logical = OverlayPainter.Measure(state, 1);
            int width = logical.Width * Density, height = logical.Height * Density;
            if (width > MaxWidth || height > MaxHeight) return;
            if (bitmap == null || bitmap.Width != width || bitmap.Height != height)
            {
                if (bitmap != null) bitmap.Dispose();
                bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                bitmap.SetResolution(96, 96);
                buffer = new byte[width * height * 4];
            }
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.ScaleTransform(Density, Density);
                painter.Draw(graphics, state, logical, 1);
            }
            var area = new Rectangle(0, 0, width, height);
            BitmapData pixels = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (pixels.Stride == width * 4) Marshal.Copy(pixels.Scan0, buffer, 0, buffer.Length);
                else
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(pixels.Scan0, y * pixels.Stride), buffer, y * width * 4, width * 4);
            }
            finally { bitmap.UnlockBits(pixels); }
            for (int alpha = 3; alpha < buffer.Length; alpha += 4)
                buffer[alpha] = (byte)((buffer[alpha] * state.Opacity + 50) / 100);

            sequence = unchecked(sequence + 2);
            view.Write(0, sequence | 1);
            Thread.MemoryBarrier();
            view.Write(8, width);
            view.Write(12, height);
            view.WriteArray(HeaderBytes, buffer, 0, buffer.Length);
            Thread.MemoryBarrier();
            view.Write(0, sequence);
            hasFrame = true;
            Heartbeat(true);
        }

        internal void Heartbeat(bool enabled)
        {
            if (enabled && hasFrame)
            {
                int ticks = Environment.TickCount;
                view.Write(4, ticks == 0 ? -1 : ticks);
                visible = true;
            }
            else if (visible)
            {
                view.Write(4, 0);
                visible = false;
            }
        }

        private static string PrepareLayer()
        {
            string path = InstallBinary(NativeResource, "LapDance.OpenXR.dll");
            string folder = Path.GetDirectoryName(path);
            string root = Path.GetDirectoryName(folder);
            string manifest = Path.Combine(root, "LapDance.OpenXR.json");
            string json = new JavaScriptSerializer().Serialize(new {
                file_format_version = "1.0.0",
                api_layer = new {
                    name = "XR_APILAYER_LAPDANCE_telemetry",
                    library_path = @".\" + Path.GetFileName(folder) + @"\" + Path.GetFileName(path),
                    api_version = "1.0",
                    implementation_version = "3",
                    description = "Lap Dance iRacing telemetry overlay",
                    disable_environment = "DISABLE_LAPDANCE_OPENXR"
                }
            });
            WriteAtomic(manifest, Encoding.UTF8.GetBytes(json));
            return manifest;
        }

        internal static string InstallBinary(string resource, string filename)
        {
            byte[] payload;
            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            using (var output = new MemoryStream())
            {
                if (source == null) throw new IOException("The native overlay component is missing.");
                source.CopyTo(output);
                payload = output.ToArray();
            }
            string version;
            using (SHA256 hash = SHA256.Create())
                version = BitConverter.ToString(hash.ComputeHash(payload), 0, 12).Replace("-", "").ToLowerInvariant();
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDance", "OpenXR");
            string binaryFolder = Path.Combine(root, version);
            Directory.CreateDirectory(binaryFolder);
            string path = Path.Combine(binaryFolder, filename);
            WriteAtomic(path, payload);
            return path;
        }

        private static void WriteAtomic(string target, byte[] content)
        {
            if (File.Exists(target) && EqualBytes(File.ReadAllBytes(target), content)) return;
            string temporary = target + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, content);
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static bool EqualBytes(byte[] existing, byte[] supplied)
        {
            if (existing.Length != supplied.Length) return false;
            for (int i = 0; i < existing.Length; i++)
                if (existing[i] != supplied[i]) return false;
            return true;
        }

        public void Dispose()
        {
            if (mouse != null) { mouse.Dispose(); mouse = null; }
            if (windowCapture != null) { windowCapture.Dispose(); windowCapture = null; }
            if (layout != null) { layout.Dispose(); layout = null; }
            if (layoutMap != null) { layoutMap.Dispose(); layoutMap = null; }
            if (view != null) { view.Write(4, 0); view.Dispose(); view = null; }
            if (surface != null) { surface.Dispose(); surface = null; }
            if (registration != null)
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                    using (var layers = root.OpenSubKey(LayerKey, true))
                        if (layers != null) layers.DeleteValue(registration, false);
                }
                catch (IOException) { }
                catch (SecurityException) { }
                catch (UnauthorizedAccessException) { }
                registration = null;
            }
            if (publisher != null)
            {
                if (ownsPublisher) publisher.ReleaseMutex();
                publisher.Dispose();
                publisher = null;
            }
            if (bitmap != null) { bitmap.Dispose(); bitmap = null; }
            painter.Dispose();
        }
    }
}
