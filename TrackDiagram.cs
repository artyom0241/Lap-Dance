using System;
using System.Drawing;
using System.IO;

namespace LapDance
{
    internal sealed class TrackDiagram
    {
        internal readonly PointF[] TurnLabels;

        internal TrackDiagram(PointF[] turnLabels)
        {
            TurnLabels = turnLabels;
        }

        internal static TrackDiagram Read(Stream data, PointF[] axis)
        {
            const int turns = 15;
            int count = axis.Length;
            if (data == null || data.Length != 12L + (count + turns) * 8L) return null;
            using (BinaryReader file = new BinaryReader(data))
            {
                if (file.ReadUInt32() != 0x3144564e || file.ReadInt32() != count) return null; // NVD1
                float width = file.ReadSingle();
                if (!(width >= 5 && width <= 30)) return null;
                // Android consumes the full standalone diagram. Windows uses
                // the same metric axis and road surface in both views.
                for (int i = 0; i < count; i++)
                    if (new PointF(file.ReadSingle(), file.ReadSingle()) != axis[i]) return null;
                PointF[] turnLabels = ReadPoints(file, turns);
                return turnLabels == null ? null : new TrackDiagram(turnLabels);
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
