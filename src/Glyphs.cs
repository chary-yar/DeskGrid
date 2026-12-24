using System.Collections.Generic;
using System.Windows.Media;

namespace DeskGrid
{
    /// <summary>标题栏统一线性矢量图标（16×16 视图盒）。</summary>
    public static class Glyphs
    {
        private static readonly Dictionary<string, Geometry> Cache = new Dictionary<string, Geometry>();

        public static Geometry Get(string name)
        {
            Geometry g;
            if (Cache.TryGetValue(name, out g)) return g;
            string data;
            switch (name)
            {
                case "add": data = "M8,3.2 L8,12.8 M3.2,8 L12.8,8"; break;
                case "folder": data = "M2.2,4.6 L6.2,4.6 L7.6,6.2 L13.8,6.2 L13.8,12.4 L2.2,12.4 Z"; break;
                case "collapse": data = "M3.6,9.8 L8,5.4 L12.4,9.8"; break;
                case "expand": data = "M3.6,6.2 L8,10.6 L12.4,6.2"; break;
                case "more": data = "M3.2,8 A1.35,1.35 0 1 0 3.201,8 Z M8,8 A1.35,1.35 0 1 0 8.001,8 Z M12.8,8 A1.35,1.35 0 1 0 12.801,8 Z"; break;
                default: data = "M3,8 L13,8"; break;
            }
            g = Geometry.Parse(data);
            g.Freeze();
            Cache[name] = g;
            return g;
        }

        public static bool IsFilled(string name)
        {
            return name == "more";
        }
    }
}