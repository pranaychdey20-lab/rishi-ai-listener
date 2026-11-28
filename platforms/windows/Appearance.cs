using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Margin
{
    internal static class Appearance
    {
        private static readonly Dictionary<string, Dictionary<string, object>> palettes = ReadPalettes();
        public static string Theme { get; private set; }
        public static event Action Changed;

        private static Dictionary<string, Dictionary<string, object>> ReadPalettes()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Margin.Palette.json"))
            using (var reader = new StreamReader(stream))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, Dictionary<string, object>>>(reader.ReadToEnd());
        }

        public static void Apply(string theme)
        {
            Theme = theme == "light" ? "light" : "dark";
            foreach (var entry in palettes[Theme])
            {
                string solid = entry.Value as string;
                Brush brush;
                if (solid != null) brush = new SolidColorBrush(ColorOf(solid));
                else
                {
                    var stops = (System.Collections.IList)entry.Value;
                    var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                    for (var index = 0; index < stops.Count; index++)
                        gradient.GradientStops.Add(new GradientStop(ColorOf((string)stops[index]), (double)index / (stops.Count - 1)));
                    brush = gradient;
                }
                brush.Freeze();
                Application.Current.Resources[entry.Key] = brush;
            }
            if (Changed != null) Changed();
        }

        private static Color ColorOf(string value) { return (Color)ColorConverter.ConvertFromString(value); }
    }
}
