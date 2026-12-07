using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace TeklaMcp.Core.Output
{
    /// <summary>What <see cref="PdfContent.Analyze"/> found in a PDF.</summary>
    public sealed class PdfContentReport
    {
        public int Streams { get; set; }

        /// <summary>Content-like streams that could be read (uncompressed or FlateDecode).</summary>
        public int DecodedStreams { get; set; }

        /// <summary>Painting / text-showing / XObject operators (S, f, B, Tj, Do, …): 0 means nothing is drawn.</summary>
        public int DrawingOperators { get; set; }

        /// <summary>Content-like streams that could not be read (other filters, predictors, corrupt data).</summary>
        public int UndecodableStreams { get; set; }

        /// <summary>
        /// True only when every content-like stream could be read: a stream that could not be read may hold the drawing, so
        /// "nothing drawn" is only claimed when nothing was left unread.
        /// </summary>
        public bool Checked => DecodedStreams > 0 && UndecodableStreams == 0;

        public bool HasDrawing => DrawingOperators > 0;
    }

    /// <summary>
    /// Minimal, read-only PDF content check: decodes FlateDecode / unfiltered streams and counts drawing operators.
    /// A heuristic, not a PDF parser - enough to tell "Tekla wrote an empty sheet" from "the drawing is there".
    /// </summary>
    public static class PdfContent
    {
        public const int MaxInflatedBytes = 64 * 1024 * 1024;

        /// <summary>Larger PDFs are not analysed (reported as unchecked).</summary>
        public const int MaxPdfBytes = 200 * 1024 * 1024;

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591); // ISO-8859-1: one char per byte

        private static readonly HashSet<string> DrawingOps = new HashSet<string>(StringComparer.Ordinal)
        {
            "S", "s", "f", "F", "f*", "B", "B*", "b", "b*", "Tj", "TJ", "'", "\"", "Do", "sh",
        };

        private static readonly string[] SkippedTypes =
        {
            "/Subtype /Image", "/Subtype/Image", "/XRef", "/ObjStm", "/Length1", "/Length2", "/Length3", "/EmbeddedFile", "/Metadata",
            "/ICCBased", "/N 3", "/N 4", "/CMapName", "/Type /CMap", "/Type/CMap",
        };

        public static PdfContentReport Analyze(byte[] pdf)
        {
            var report = new PdfContentReport();
            if (pdf == null || pdf.Length == 0 || pdf.Length > MaxPdfBytes)
            {
                return report;
            }

            string text = Latin1.GetString(pdf);
            int pos = 0;
            while ((pos = text.IndexOf("stream", pos, StringComparison.Ordinal)) >= 0)
            {
                if (IsEndStreamKeyword(text, pos))
                {
                    pos += 6;
                    continue;
                }

                int dataStart = AfterEol(text, pos + 6);
                int end = dataStart < 0 ? -1 : text.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }

                report.Streams++;
                string dict = DictionaryBefore(text, pos);
                pos = end + 9;
                if (ShouldSkip(dict))
                {
                    continue;
                }

                byte[]? data = Decode(pdf, dataStart, TrimEol(text, dataStart, end) - dataStart, dict);
                if (data == null)
                {
                    report.UndecodableStreams++;
                    continue;
                }

                report.DecodedStreams++;
                report.DrawingOperators += CountDrawingOperators(Latin1.GetString(data));
            }

            return report;
        }

        internal static int CountDrawingOperators(string content)
        {
            int count = 0;
            var token = new StringBuilder();
            bool inString = false;
            bool escaped = false;
            int depth = 0;
            foreach (char c in content)
            {
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (c == '\\')
                    {
                        escaped = true;
                    }
                    else if (c == '(')
                    {
                        depth++;
                    }
                    else if (c == ')' && --depth == 0)
                    {
                        inString = false;
                    }

                    continue;
                }

                if (c == '(')
                {
                    count += Flush(token);
                    inString = true;
                    depth = 1;
                    continue;
                }

                if (char.IsWhiteSpace(c) || c == '[' || c == ']' || c == '<' || c == '>' || c == '/' || c == '{' || c == '}')
                {
                    count += Flush(token);
                    continue;
                }

                token.Append(c);
            }

            return count + Flush(token);
        }

        private static int Flush(StringBuilder token)
        {
            if (token.Length == 0)
            {
                return 0;
            }

            bool op = DrawingOps.Contains(token.ToString());
            token.Clear();
            return op ? 1 : 0;
        }

        private static bool IsEndStreamKeyword(string text, int pos) => pos >= 3 && string.CompareOrdinal(text, pos - 3, "end", 0, 3) == 0;

        private static int AfterEol(string text, int i)
        {
            if (i < text.Length && text[i] == '\r')
            {
                i++;
            }

            if (i < text.Length && text[i] == '\n')
            {
                i++;
            }

            return i <= text.Length ? i : -1;
        }

        private static int TrimEol(string text, int start, int end)
        {
            if (end > start && text[end - 1] == '\n')
            {
                end--;
            }

            if (end > start && text[end - 1] == '\r')
            {
                end--;
            }

            return end;
        }

        /// <summary>The object's dictionary: from its "obj" keyword (so nested &lt;&lt;..&gt;&gt; such as /DecodeParms do not hide /Filter).</summary>
        private static string DictionaryBefore(string text, int streamPos)
        {
            int window = Math.Min(streamPos, 8192);
            int obj = text.LastIndexOf("obj", streamPos, window, StringComparison.Ordinal);
            int open = obj >= 0 ? obj : text.LastIndexOf("<<", streamPos, window, StringComparison.Ordinal);
            return open < 0 ? "" : text.Substring(open, streamPos - open);
        }

        private static bool ShouldSkip(string dict)
        {
            foreach (string t in SkippedTypes)
            {
                if (dict.IndexOf(t, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static byte[]? Decode(byte[] pdf, int start, int length, string dict)
        {
            if (length <= 0)
            {
                return Array.Empty<byte>();
            }

            bool flate = dict.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0;
            bool filtered = dict.IndexOf("/Filter", StringComparison.Ordinal) >= 0;
            if (!filtered)
            {
                var raw = new byte[length];
                Buffer.BlockCopy(pdf, start, raw, 0, length);
                return raw;
            }

            if (!flate || dict.IndexOf("/DecodeParms", StringComparison.Ordinal) >= 0 || length < 2)
            {
                return null; // other filters (images, predictors): not content we count
            }

            try
            {
                // zlib wrapper: 2-byte header, then raw deflate.
                using (var input = new MemoryStream(pdf, start + 2, length - 2))
                using (var inflate = new DeflateStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = inflate.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        output.Write(buffer, 0, read);
                        if (output.Length > MaxInflatedBytes)
                        {
                            return null;
                        }
                    }

                    return output.ToArray();
                }
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }
    }
}
