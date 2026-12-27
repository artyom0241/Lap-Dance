using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LapDance
{
    internal sealed class IbtFile : IDisposable
    {
        internal const int Boolean = 1, Integer = 2, Float = 4, Double = 5;
        private const int HeaderSize = 144, VariableSize = 144;
        private readonly FileStream bytes;
        private readonly BinaryReader reader;
        private readonly int rows, stride, dataOffset, infoOffset, infoLength;
        private readonly Dictionary<string, Variable> variables = new Dictionary<string, Variable>(StringComparer.Ordinal);

        internal IbtFile(string path)
        {
            bytes = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            reader = new BinaryReader(bytes);
            try
            {
                if (bytes.Length < HeaderSize || reader.ReadInt32() != 2) throw Invalid();
                bytes.Position = 8;
                int sampleRate = reader.ReadInt32();
                bytes.Position = 16;
                infoLength = reader.ReadInt32();
                infoOffset = reader.ReadInt32();
                int count = reader.ReadInt32(), table = reader.ReadInt32(), buffers = reader.ReadInt32();
                stride = reader.ReadInt32();
                bytes.Position = 52;
                dataOffset = reader.ReadInt32();
                bytes.Position = 140;
                rows = reader.ReadInt32();
                if (sampleRate <= 0 || count < 1 || count > 8192 || table < HeaderSize || buffers < 1 || buffers > 4 ||
                    stride < 12 || stride > 1048576 || dataOffset < table + (long)count * VariableSize ||
                    rows <= 1 || dataOffset + (long)rows * stride > bytes.Length)
                    throw Invalid();
                for (int i = 0; i < count; i++)
                {
                    bytes.Position = table + (long)i * VariableSize;
                    int type = reader.ReadInt32(), offset = reader.ReadInt32(), elements = reader.ReadInt32();
                    reader.ReadInt32();
                    string name = Encoding.ASCII.GetString(reader.ReadBytes(32)).TrimEnd('\0');
                    int size = type == Double ? 8 : type == Boolean ? 1 : 4;
                    if (elements == 1 && offset >= 0 && offset <= stride - size)
                        variables[name] = new Variable(type, offset);
                }
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        }

        internal int Column(string name, int type)
        {
            Variable column;
            return variables.TryGetValue(name, out column) && column.Type == type ? column.Offset : -1;
        }

        internal Dictionary<string, string> WeekendInfo()
        {
            if (infoOffset < HeaderSize || infoLength <= 0 || infoLength > 8 * 1024 * 1024 ||
                infoOffset + (long)infoLength > dataOffset) return new Dictionary<string, string>(StringComparer.Ordinal);
            bytes.Position = infoOffset;
            byte[] yaml = reader.ReadBytes(infoLength);
            return ParseWeekendInfo(Encoding.UTF8.GetString(yaml));
        }

        internal static Dictionary<string, string> ParseWeekendInfo(string yaml)
        {
            var info = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var input = new StringReader(yaml))
            {
                bool weekend = false;
                string line;
                while ((line = input.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (!char.IsWhiteSpace(line[0]))
                    {
                        if (weekend) break;
                        weekend = line.TrimEnd() == "WeekendInfo:";
                        continue;
                    }
                    if (!weekend) continue;
                    int value = line.IndexOf(':');
                    if (value < 0) continue;
                    string name = line.Substring(0, value).Trim();
                    if (name.StartsWith("Track", StringComparison.Ordinal))
                        info[name] = line.Substring(value + 1).Trim(' ', '\t', '\0', '"', '\'');
                }
            }
            return info;
        }

        // Each row borrows a block until the next MoveNext call.
        internal IEnumerable<Row> ReadRows()
        {
            bytes.Position = dataOffset;
            int blockRows = Math.Max(1, 524288 / stride);
            byte[] block = new byte[blockRows * stride];
            for (int row = 0; row < rows;)
            {
                int count = Math.Min(blockRows, rows - row), length = count * stride, read = 0;
                while (read < length)
                {
                    int received = reader.Read(block, read, length - read);
                    if (received == 0) throw Invalid();
                    read += received;
                }
                for (int at = 0; at < length; at += stride) yield return new Row(block, at);
                row += count;
            }
        }

        internal static InvalidDataException Invalid()
        {
            return new InvalidDataException(Ui.T("Этот IBT повреждён или в нём отсутствуют нужные каналы телеметрии.",
                "This IBT is damaged or missing the required telemetry channels."));
        }

        public void Dispose() { reader.Dispose(); }

        private struct Variable
        {
            internal readonly int Type, Offset;
            internal Variable(int type, int offset) { Type = type; Offset = offset; }
        }

        internal struct Row
        {
            private readonly byte[] buffer;
            private readonly int start;
            internal Row(byte[] buffer, int start) { this.buffer = buffer; this.start = start; }
            internal double Double(int offset) { return BitConverter.ToDouble(buffer, start + offset); }
            internal float Float(int offset) { return BitConverter.ToSingle(buffer, start + offset); }
            internal int Int(int offset) { return BitConverter.ToInt32(buffer, start + offset); }
            internal bool Bool(int offset) { return buffer[start + offset] != 0; }
        }
    }
}
