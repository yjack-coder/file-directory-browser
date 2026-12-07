using System.Globalization;
using System.Text.RegularExpressions;
using TestProject.Infrastructure;

namespace TestProject.Services {
    /// <summary>
    /// A small search language, parsed once per request and then tested against many entries.
    ///
    ///   report                 name contains "report" (case-insensitive)
    ///   "annual report"        quoted phrase, spaces included
    ///   *.csv  / data_??.txt   wildcards match the whole name
    ///   ext:pdf,png            extension is one of these
    ///   type:file / type:folder
    ///   size>10mb  size<=2kb   units: b, kb, mb, gb (powers of 1024)
    ///   modified>2026-01-01    also &lt;, &gt;=, &lt;=
    ///
    /// All parts must match (AND). The parser is hand-written on purpose: it is short, it gives
    /// precise error messages, and it compiles each wildcard to a Regex only once.
    /// </summary>
    public sealed class SearchQuery {
        public enum EntryKind { Any, File, Folder }

        private readonly List<string> _contains = new();
        private readonly List<Regex> _wildcards = new();
        private readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Func<long, bool>> _sizeTests = new();
        private readonly List<Func<DateTime, bool>> _dateTests = new();

        public EntryKind Kind { get; private set; } = EntryKind.Any;
        public string Text { get; }

        /// <summary>True when the query only uses filters (for example "ext:pdf"), with no name terms.</summary>
        public bool HasNameTerms => _contains.Count > 0 || _wildcards.Count > 0;

        private static readonly Regex Comparison = new(@"^(size|modified)(>=|<=|>|<|=)(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SizeValue = new(@"^(\d+(?:\.\d+)?)(b|kb|mb|gb|tb)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private SearchQuery(string text) => Text = text;

        public static SearchQuery Parse(string? text) {
            var query = new SearchQuery(text?.Trim() ?? "");
            foreach (var token in Tokenize(query.Text)) query.AddToken(token);
            if (!query.HasNameTerms && query._extensions.Count == 0 && query.Kind == EntryKind.Any &&
                query._sizeTests.Count == 0 && query._dateTests.Count == 0) {
                throw FileBrowserException.BadRequest("Enter something to search for.");
            }
            return query;
        }

        /// <summary>Splits on spaces but keeps "quoted phrases" together.</summary>
        internal static IEnumerable<string> Tokenize(string text) {
            var i = 0;
            while (i < text.Length) {
                if (char.IsWhiteSpace(text[i])) { i++; continue; }
                if (text[i] == '"') {
                    var end = text.IndexOf('"', i + 1);
                    if (end < 0) throw FileBrowserException.BadRequest("A quote is not closed.");
                    if (end > i + 1) yield return "\u0001" + text[(i + 1)..end]; // marker: literal phrase
                    i = end + 1;
                    continue;
                }
                var start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                yield return text[start..i];
            }
        }

        private void AddToken(string token) {
            if (token[0] == '\u0001') { _contains.Add(token[1..]); return; }

            var colon = token.IndexOf(':');
            if (colon > 0) {
                var key = token[..colon].ToLowerInvariant();
                var value = token[(colon + 1)..];
                switch (key) {
                    case "ext":
                        foreach (var e in value.Split(',', StringSplitOptions.RemoveEmptyEntries)) _extensions.Add(e.TrimStart('.'));
                        if (_extensions.Count == 0) throw FileBrowserException.BadRequest("ext: needs a value, for example ext:pdf.");
                        return;
                    case "type":
                        Kind = value.ToLowerInvariant() switch {
                            "file" or "files" => EntryKind.File,
                            "folder" or "folders" or "dir" or "directory" => EntryKind.Folder,
                            _ => throw FileBrowserException.BadRequest("type: must be 'file' or 'folder'."),
                        };
                        return;
                }
            }

            var match = Comparison.Match(token);
            if (match.Success) {
                var op = match.Groups[2].Value;
                var raw = match.Groups[3].Value;
                if (match.Groups[1].Value.Equals("size", StringComparison.OrdinalIgnoreCase)) {
                    _sizeTests.Add(Compare(op, ParseSize(raw)));
                }
                else {
                    if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal, out var date)) {
                        throw FileBrowserException.BadRequest($"'{raw}' is not a date. Use the form 2026-01-31.");
                    }
                    _dateTests.Add(Compare(op, date));
                }
                return;
            }

            if (token.IndexOfAny(new[] { '*', '?' }) >= 0) {
                _wildcards.Add(WildcardToRegex(token));
            }
            else {
                _contains.Add(token);
            }
        }

        public bool Matches(string name, bool isDirectory, long size, DateTime modifiedUtc) {
            if (Kind == EntryKind.File && isDirectory) return false;
            if (Kind == EntryKind.Folder && !isDirectory) return false;
            if (_extensions.Count > 0) {
                if (isDirectory) return false;
                var ext = Path.GetExtension(name);
                if (ext.Length < 2 || !_extensions.Contains(ext[1..])) return false;
            }
            foreach (var term in _contains) {
                if (name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            foreach (var regex in _wildcards) {
                if (!regex.IsMatch(name)) return false;
            }
            // Folder sizes are not known cheaply during a search, so size filters apply to files only.
            if (_sizeTests.Count > 0 && (isDirectory || !_sizeTests.All(t => t(size)))) return false;
            foreach (var test in _dateTests) {
                if (!test(modifiedUtc)) return false;
            }
            return true;
        }

        /// <summary>Lower is better: exact name, then prefix, then anything else; ties go to shallower paths.</summary>
        public int Rank(string name) {
            if (_contains.Count == 0) return 3;
            var first = _contains[0];
            if (name.Equals(first, StringComparison.OrdinalIgnoreCase)) return 0;
            if (Path.GetFileNameWithoutExtension(name).Equals(first, StringComparison.OrdinalIgnoreCase)) return 1;
            if (name.StartsWith(first, StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        internal static long ParseSize(string raw) {
            var m = SizeValue.Match(raw);
            if (!m.Success) throw FileBrowserException.BadRequest($"'{raw}' is not a size. Use a form like 10mb or 512kb.");
            var number = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var power = m.Groups[2].Value.ToLowerInvariant() switch {
                "" or "b" => 0, "kb" => 1, "mb" => 2, "gb" => 3, _ => 4,
            };
            return (long)(number * Math.Pow(1024, power));
        }

        private static Func<T, bool> Compare<T>(string op, T bound) where T : IComparable<T> => op switch {
            ">" => v => v.CompareTo(bound) > 0,
            ">=" => v => v.CompareTo(bound) >= 0,
            "<" => v => v.CompareTo(bound) < 0,
            "<=" => v => v.CompareTo(bound) <= 0,
            _ => v => v.CompareTo(bound) == 0,
        };

        internal static Regex WildcardToRegex(string pattern) {
            var body = Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".");
            return new Regex("^" + body + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(50)); // a timeout so a pathological pattern cannot stall the server
        }
    }
}
