using System.Text;

namespace LightLag
{
    /// <summary>
    /// Tooltip text for stock's <c>TooltipController_Text</c>, which doesn't wrap: lines longer
    /// than <see cref="LineLength"/> characters are broken at spaces. Rich-text tags don't count
    /// toward the length, and existing line breaks are kept.
    /// </summary>
    internal static class Tooltips
    {
        internal const int LineLength = 50;

        internal static string Wrap(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var result = new StringBuilder(text.Length + 8);
            string[] lines = text.Split('\n');
            for (int l = 0; l < lines.Length; l++)
            {
                if (l > 0) result.Append('\n');
                int visible = 0;
                foreach (string word in lines[l].Split(' '))
                {
                    int length = VisibleLength(word);
                    if (visible > 0 && visible + 1 + length > LineLength)
                    {
                        result.Append('\n');
                        visible = 0;
                    }
                    else if (visible > 0 || result.Length > 0 && result[result.Length - 1] != '\n')
                    {
                        result.Append(' ');
                        visible++;
                    }
                    result.Append(word);
                    visible += length;
                }
            }
            return result.ToString();
        }

        private static int VisibleLength(string word)
        {
            int length = 0;
            bool tag = false;
            foreach (char c in word)
            {
                if (c == '<') tag = true;
                else if (c == '>' && tag) tag = false;
                else if (!tag) length++;
            }
            return length;
        }
    }
}
