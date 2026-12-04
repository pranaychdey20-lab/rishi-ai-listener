using System.Text.RegularExpressions;

namespace Margin
{
    internal static class RoboticsVocabulary
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex Topic = new Regex(@"\b(?:robots?|kinematics|prismatic joint|end[- ]effector|degrees of freedom|mat\s*lab)\b", Options);
        private static readonly Regex Terms = new Regex(@"\b(mat\s*lab|skara|scara|puma|end[- ]effector)\b", Options);

        public static string Normalize(string transcript)
        {
            if (string.IsNullOrEmpty(transcript) || !Topic.IsMatch(transcript)) return transcript;
            return Terms.Replace(transcript, match =>
            {
                switch (match.Value.ToLowerInvariant().Replace(" ", ""))
                {
                    case "matlab": return "MATLAB";
                    case "skara":
                    case "scara": return "SCARA";
                    case "puma": return "PUMA";
                    default: return "end-effector";
                }
            });
        }
    }
}
