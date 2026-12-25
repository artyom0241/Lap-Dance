using System;
using System.Drawing;
using System.IO;

namespace LapDance
{
    internal sealed class TrackDiagram
    {
        private readonly PointF[] axis, normals;
        internal readonly PointF[] TurnLabels;
        internal readonly TrackSurface Surface;

        private TrackDiagram(PointF[] axis, PointF[] normals, float width, PointF[] turnLabels)
        {
            this.axis = axis;
            this.normals = normals;
            TurnLabels = turnLabels;
            Surface = TrackSurface.Centered(axis, normals, width);
        }

        internal void At(double fraction, out PointF center, out PointF left)
        {
            double position = Values.Clamp(fraction, 0, 1) * (axis.Length - 1);
            int a = (int)position, b = Math.Min(a + 1, axis.Length - 1);
            float part = (float)(position - a);
            center = Interpolate(axis[a], axis[b], part);
            PointF direction = Interpolate(normals[a], normals[b], part);
            float length = (float)Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            left = new PointF(direction.X / length, direction.Y / length);
        }

        private static PointF Interpolate(PointF a, PointF b, float part)
        {
            return new PointF(a.X + (b.X - a.X) * part, a.Y + (b.Y - a.Y) * part);
        }

        internal static TrackDiagram Read(Stream data, int count)
        {
            const int turns = 15;
            if (data == null || data.Length != 12L + (count + turns) * 8L) return null;
            using (BinaryReader file = new BinaryReader(data))
            {
                if (file.ReadUInt32() != 0x3144564e || file.ReadInt32() != count) return null; // NVD1
                float width = file.ReadSingle();
                if (!(width >= 5 && width <= 30)) return null;
                PointF[] axis = ReadPoints(file, count), turnLabels = ReadPoints(file, turns);
                if (axis == null || turnLabels == null || axis[0] != axis[count - 1]) return null;

                int intervals = count - 1;
                PointF[] normals = new PointF[count];
                for (int i = 0; i < intervals; i++)
                {
                    PointF a = axis[(i + intervals - 1) % intervals], b = axis[(i + 1) % intervals];
                    float dx = b.X - a.X, dy = b.Y - a.Y;
                    float length = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (length < .01f) return null;
                    normals[i] = new PointF(dy / length, -dx / length);
                }
                normals[intervals] = normals[0];
                return new TrackDiagram(axis, normals, width, turnLabels);
            }
        }

        private static PointF[] ReadPoints(BinaryReader file, int count)
        {
            PointF[] result = new PointF[count];
            for (int i = 0; i < count; i++)
            {
                float x = file.ReadSingle(), y = file.ReadSingle();
                if (!(Math.Abs(x) < 10000 && Math.Abs(y) < 10000)) return null;
                result[i] = new PointF(x, y);
            }
            return result;
        }
    }
}
