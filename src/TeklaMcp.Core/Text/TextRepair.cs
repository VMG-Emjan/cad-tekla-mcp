using System;
using System.Text;

namespace TeklaMcp.Core.Text
{
    /// <summary>
    /// Tekla returns some strings (notably plot file names built from the environment's templates) as 8-bit text
    /// decoded with the wrong code page, e.g. Polish "Zespół" arrives as "Zespó³" (cp1250 bytes read as cp1252).
    /// <see cref="FixMisdecoded"/> reverses that only when it is unambiguous: the text must be fully representable in
    /// cp1252, contain at least one non-ASCII character, and decode differently in the target code page.
    /// Correct text ("Zespół", Turkish "İÇ") contains characters cp1252 cannot hold and is returned unchanged.
    /// </summary>
    public static class TextRepair
    {
        public const string CodePageVariable = "TEKLA_MCP_PLOT_NAME_CODEPAGE";
        public const int DefaultCodePage = 1250;

        private static readonly Encoding? Cp1252;

        /// <summary>
        /// cp1252 characters that show up when cp1250 text (Polish/Czech letters ł ą ś ź ż Ł Ą Ś Ż …) is misread and that
        /// practically never occur in real names. Without one of them the text is left alone ("Español" stays).
        /// </summary>
        private const string Markers = "³¹¥£¿¯œŸŒ";

        static TextRepair()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Cp1252 = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        }

        /// <summary>Code page from TEKLA_MCP_PLOT_NAME_CODEPAGE (0 disables the repair); default 1250 (Poland env).</summary>
        public static int CodePageFromEnvironment()
        {
            string? value = Environment.GetEnvironmentVariable(CodePageVariable);
            return int.TryParse(value, out int cp) && cp >= 0 ? cp : DefaultCodePage;
        }

        public static string FixMisdecoded(string? text, int codePage)
        {
            string s = text ?? "";
            if (codePage <= 0 || codePage == 1252 || s.Length == 0 || Cp1252 == null || IsAscii(s) || s.IndexOfAny(Markers.ToCharArray()) < 0)
            {
                return s;
            }

            byte[] bytes;
            try
            {
                bytes = Cp1252.GetBytes(s);
            }
            catch (EncoderFallbackException)
            {
                return s; // contains characters cp1252 cannot hold → already proper Unicode
            }

            try
            {
                Encoding target = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                string repaired = target.GetString(bytes);
                return repaired.IndexOf('�') >= 0 ? s : repaired;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is DecoderFallbackException)
            {
                return s;
            }
        }

        private static bool IsAscii(string s)
        {
            foreach (char c in s)
            {
                if (c > 127)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
