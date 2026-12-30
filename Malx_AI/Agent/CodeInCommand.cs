using System.Text.RegularExpressions;

namespace Malx_AI.Agent
{
    /// <summary>Signs in code on a command line ("python -c", "node -e") that it leaves the project. The same on every system.</summary>
    internal static class CodeInCommand
    {
        private static readonly Regex Home = new(
            @"expanduser|expandvars|\bPath\s*\.\s*home\b|\.\s*home\s*\(|\bhomedir\b|userInfo\s*\(|(?<![\\/])\b(?:USERPROFILE|LOCALAPPDATA|APPDATA|HOMEPATH|HOMEDRIVE|HOMESHARE|OneDrive|ProgramData|SystemDrive|SystemRoot|windir)\b(?![\\/])"
            + @"|GetFolderPath|SpecialFolder|SHGetFolder|SHGetKnownFolder|\bgettempdir\b|\btmpdir\s*\(|\.parents\b|\bdirname\s*\(\s*(?:os\.getcwd|process\.cwd|os\.path\.abspath|__dirname)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Parent = new(@"\.parent\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex FullPath = new(@"cwd|resolve|absolute|abspath|realpath|__file__|DirectoryInfo", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Temp = new(
            @"(?:\btempfile\s*\.\s*)?\bgettempdir\s*\(\s*\)|\btmpdir\s*\(\s*\)|\benviron(?:\.get)?\s*[\[(]\s*['""](?:TE?MP|TMPDIR)['""]\s*[\])]|\bgetenv\s*\(\s*['""](?:TE?MP|TMPDIR)['""]\s*\)|\bprocess\.env\.(?:TE?MP|TMPDIR)\b", RegexOptions.Compiled);
        // chr(65) is a letter. Only what could be part of a path or hide a name matters.
        private static readonly Regex Letter = new(@"\bchr\s*\(\s*(?:4[89]|5[0-7]|6[5-9]|[78]\d|90|9[7-9]|1[01]\d|12[0-2])\s*\)", RegexOptions.Compiled);
        // Text packed so that whoever is asked could not read it.
        public static readonly Regex Packed = new(@"b64decode|\batob\s*\(|fromhex|unhexlify|FromBase64String", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Hidden = new(
            @"\bchr\s*\(|fromCharCode|fromCodePoint|['""]base64['""]|\\x(?:2e|2f|5c|3a|7e)|\\u00(?:2e|2f|5c|3a|7e)|\.\s*(?:sep|pardir|altsep)\b|\bimport\b[^;\r\n]*\b(?:sep|pardir|altsep)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Environment = new(
            @"(?:\benviron\b(?:\.get)?|\bgetenv|process\.env|\bENV)(?!\s*(?:[\[(]\s*['""](?!(?:HOME|TEMP|TMP|TMPDIR|PUBLIC|PATH|XDG_\w+)\b)\w+['""]|\.(?!(?:HOME|TEMP|TMP|TMPDIR|PUBLIC|PATH|XDG_\w+)\b)[A-Z_][A-Z0-9_]*\b))",
            RegexOptions.Compiled);

        /// <summary>The code without letters written as numbers and without what leads to the project's own temporary folder.</summary>
        public static string Plain(string code, bool hasTemp)
        {
            string text = Letter.Replace(code, "''");
            return hasTemp && !Regex.IsMatch(text, @"dirname|parent|split|slice|substr|\[\s*-?\d*\s*:", RegexOptions.IgnoreCase) ? Temp.Replace(text, "''") : text;
        }

        /// <summary>It asks for the home folder, a setting or a folder above, or puts a name together out of sight.</summary>
        public static bool LeadsAnywhere(string text, bool python) =>
            Hidden.IsMatch(text) || Environment.IsMatch(text) || Home.IsMatch(text) || Parent.IsMatch(text) && (!python || FullPath.IsMatch(text));

        /// <summary>Whether a place in Python code lies inside a quoted text. In doubt it does.</summary>
        public static bool InText(string code, int at)
        {
            char open = '\0';
            bool there = false;
            for (int i = 0; i < code.Length; i++)
            {
                if (i == at)
                    there = open != '\0';
                if (open != '\0' && code[i] == '\\')
                    i++;
                else if (open == '\0' && code[i] == '#')
                    return true;
                else if (code[i] is '\'' or '"' && (open == '\0' || open == code[i]))
                    open = open == '\0' ? code[i] : '\0';
            }
            return there || open != '\0';
        }
    }
}
