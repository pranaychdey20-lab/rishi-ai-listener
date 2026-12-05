using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace Margin
{
    internal static class RishiShortcuts
    {
        public static Dictionary<string, string> Defaults()
        {
            return new Dictionary<string, string>
            {
                { "listen", "164" }, { "screen", "165" }, { "hide", "162" },
                { "replace", "16+164" }, { "ask", "13+17" }, { "hideFocused", "27" }
            };
        }

        public static string Read(Settings settings, string action)
        {
            string value;
            return settings.Shortcuts.TryGetValue(action, out value) ? value : Defaults()[action];
        }

        public static string Label(string chord)
        {
            return string.Join(" + ", chord.Split('+').Select(key =>
            {
                int value = int.Parse(key);
                switch (value)
                {
                    case 16: return "Shift";
                    case 17: return "Ctrl";
                    case 162: return "Left Ctrl";
                    case 163: return "Right Ctrl";
                    case 164: return "Left Alt";
                    case 165: return "Right Alt";
                    default: return KeyInterop.KeyFromVirtualKey(value).ToString();
                }
            }));
        }

        public static string Chord(IEnumerable<int> keys)
        {
            var raw = keys.Distinct().ToArray();
            return string.Join("+", raw.Select(key => key == 160 || key == 161 ? 16 :
                raw.Length > 1 && (key == 162 || key == 163) ? 17 : key).Distinct().OrderBy(key => key));
        }

        public static bool IsGlobalAction(string action)
        {
            return action != "ask" && action != "hideFocused";
        }

        public static bool CanBind(string action, string gesture)
        {
            if (!IsGlobalAction(action) || gesture.IndexOf('+') >= 0) return true;
            int key = int.Parse(gesture);
            return key >= 112 && key <= 135 || key >= 162 && key <= 165;
        }
    }
}
