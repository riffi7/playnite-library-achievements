using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LibraryAchievements
{
    public static class SteamCache
    {
        static string ReadText(BinaryReader reader)
        {
            var bytes = new List<byte>();
            byte value;
            while ((value = reader.ReadByte()) != 0) bytes.Add(value);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        static Dictionary<string, object> ReadMap(BinaryReader reader, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Invalid Steam cache nesting.");
            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (;;)
            {
                var type = reader.ReadByte();
                if (type == 8) return result;
                var key = ReadText(reader);
                switch (type)
                {
                    case 0: result[key] = ReadMap(reader, depth + 1); break;
                    case 1: result[key] = ReadText(reader); break;
                    case 2: result[key] = reader.ReadUInt32(); break;
                    case 3: result[key] = reader.ReadSingle(); break;
                    case 7: result[key] = reader.ReadUInt64(); break;
                    default: throw new InvalidDataException("Unsupported Steam cache field.");
                }
            }
        }

        public static Dictionary<string, object> Read(string path)
        {
            using (var reader = new BinaryReader(new MemoryStream(File.ReadAllBytes(path))))
                return ReadMap(reader, 0);
        }
    }
}
