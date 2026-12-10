using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AuxForeverCompanion.Core
{
    public sealed class ManifestMarket
    {
        public string Slug { get; set; }
        public string Label { get; set; }
        public string Ruleset { get; set; }
        public string Faction { get; set; }
        public int HouseId { get; set; }
        public long UpdatedUnix { get; set; }
        public int ItemCount { get; set; }
    }

    public sealed class ManifestData
    {
        public int Version { get; set; }
        public long UpdatedUnix { get; set; }
        public string LatestAppVersion { get; set; }
        public Dictionary<string, List<ManifestMarket>> Regions { get; set; }
    }

    public sealed class MarketItemPrice
    {
        public int ItemId { get; set; }
        public long MarketCopper { get; set; }
        public long LowestCopper { get; set; }
        public long UsualCopper { get; set; }
        public long UnitsListed { get; set; }
        public int HistoryDays { get; set; }
    }

    public sealed class MarketSnapshot
    {
        public int Version { get; set; }
        public string Region { get; set; }
        public string MarketSlug { get; set; }
        public int HouseId { get; set; }
        public long UpdatedUnix { get; set; }
        public int ItemCount { get; set; }
        public List<MarketItemPrice> Items { get; set; }
    }

    /// <summary>
    /// Minimal zero-dependency strict JSON parser and numeric schema validator.
    /// Rejects non-integer price fields, unexpected types, or unsafe slugs so downloaded
    /// data can never inject executable Lua code.
    /// </summary>
    public static class StrictJson
    {
        public const int ExpectedSchemaVersion = 1;

        public static bool IsSafeSlug(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 48)
                return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                if (!ok)
                    return false;
            }
            return true;
        }

        public static bool IsSafeRegion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 2 || value.Length > 4)
                return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < 'a' || c > 'z')
                    return false;
            }
            return true;
        }

        public static bool IsSafeSemVer(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 15)
                return false;
            string[] parts = value.Split('.');
            if (parts.Length != 3)
                return false;
            for (int p = 0; p < 3; p++)
            {
                string part = parts[p];
                if (part.Length == 0 || part.Length > 4)
                    return false;
                for (int i = 0; i < part.Length; i++)
                {
                    if (part[i] < '0' || part[i] > '9')
                        return false;
                }
            }
            return true;
        }

        public static bool TryParseSemVer(string value, out int major, out int minor, out int patch)
        {
            major = 0;
            minor = 0;
            patch = 0;
            if (string.IsNullOrWhiteSpace(value))
                return false;
            string s = value.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1);
            if (!IsSafeSemVer(s))
                return false;
            string[] parts = s.Split('.');
            return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major) &&
                   int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor) &&
                   int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch);
        }

        public static bool IsNewerVersion(string currentVersion, string candidateVersion)
        {
            int curMaj, curMin, curPat;
            int candMaj, candMin, candPat;
            if (!TryParseSemVer(currentVersion, out curMaj, out curMin, out curPat))
                return false;
            if (!TryParseSemVer(candidateVersion, out candMaj, out candMin, out candPat))
                return false;
            if (candMaj != curMaj) return candMaj > curMaj;
            if (candMin != curMin) return candMin > curMin;
            return candPat > curPat;
        }

        public static ManifestData ParseManifest(string json)
        {
            var root = RequireObject(Parse(json), "manifest root");
            int version = (int)RequireInt64(root, "v", 1, 100);
            if (version != ExpectedSchemaVersion)
                throw new InvalidDataException("Unsupported manifest schema version: " + version);

            long updated = RequireInt64(root, "u", 0, 4102444800L);
            var regionsObj = RequireObject(GetRequired(root, "regions"), "regions");
            var regions = new Dictionary<string, List<ManifestMarket>>(StringComparer.Ordinal);

            foreach (var regionEntry in regionsObj)
            {
                if (!IsSafeRegion(regionEntry.Key))
                    throw new InvalidDataException("Unsafe region code in manifest: " + regionEntry.Key);

                var marketMap = RequireObject(regionEntry.Value, "region " + regionEntry.Key);
                var list = new List<ManifestMarket>();
                foreach (var marketEntry in marketMap)
                {
                    if (!IsSafeSlug(marketEntry.Key))
                        throw new InvalidDataException("Unsafe market slug in manifest: " + marketEntry.Key);

                    var mObj = RequireObject(marketEntry.Value, "market " + marketEntry.Key);
                    string label = RequireSafeText(mObj, "label", 64);
                    string ruleset = RequireString(mObj, "ruleset");
                    string faction = RequireString(mObj, "faction");
                    if (!IsSafeSlug(ruleset) || !IsSafeSlug(faction))
                        throw new InvalidDataException("Unsafe ruleset/faction in manifest.");

                    int house = (int)RequireInt64(mObj, "house", 1, 1000000);
                    long mUpdated = RequireInt64(mObj, "u", 0, 4102444800L);
                    int count = (int)RequireInt64(mObj, "n", 0, 5000000);

                    list.Add(new ManifestMarket
                    {
                        Slug = marketEntry.Key,
                        Label = label,
                        Ruleset = ruleset,
                        Faction = faction,
                        HouseId = house,
                        UpdatedUnix = mUpdated,
                        ItemCount = count
                    });
                }
                list.Sort((a, b) => string.CompareOrdinal(a.Slug, b.Slug));
                regions[regionEntry.Key] = list;
            }

            string latestAppVersion = null;
            object rawAppVersion;
            if (root.TryGetValue("app_version", out rawAppVersion))
            {
                string s = rawAppVersion as string;
                if (IsSafeSemVer(s))
                    latestAppVersion = s;
            }

            return new ManifestData
            {
                Version = version,
                UpdatedUnix = updated,
                LatestAppVersion = latestAppVersion,
                Regions = regions
            };
        }

        public static MarketSnapshot ParseMarketSnapshot(string json, string expectedRegion, string expectedMarket)
        {
            var root = RequireObject(Parse(json), "market snapshot root");
            int version = (int)RequireInt64(root, "v", 1, 100);
            if (version != ExpectedSchemaVersion)
                throw new InvalidDataException("Unsupported market schema version: " + version);

            string region = RequireString(root, "r");
            string market = RequireString(root, "m");
            if (!IsSafeRegion(region) || !IsSafeSlug(market))
                throw new InvalidDataException("Unsafe region or market identifier in snapshot.");
            if (!string.IsNullOrEmpty(expectedRegion) && !string.Equals(region, expectedRegion, StringComparison.Ordinal))
                throw new InvalidDataException("Snapshot region mismatch: expected " + expectedRegion + ", got " + region);
            if (!string.IsNullOrEmpty(expectedMarket) && !string.Equals(market, expectedMarket, StringComparison.Ordinal))
                throw new InvalidDataException("Snapshot market mismatch: expected " + expectedMarket + ", got " + market);

            int houseId = (int)RequireInt64(root, "h", 1, 1000000);
            long updated = RequireInt64(root, "u", 1, 4102444800L);
            int declaredCount = (int)RequireInt64(root, "n", 0, 5000000);

            var itemsObj = RequireObject(GetRequired(root, "i"), "items");
            var items = new List<MarketItemPrice>(itemsObj.Count);

            foreach (var entry in itemsObj)
            {
                int itemId;
                if (!int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out itemId) || itemId <= 0)
                    throw new InvalidDataException("Invalid non-integer item ID: " + entry.Key);

                var tuple = RequireArray(entry.Value, "item " + itemId);
                if (tuple.Count != 5)
                    throw new InvalidDataException("Item " + itemId + " must have exactly 5 numeric values.");

                long marketCopper = RequireLongValue(tuple[0], "market", 1, 999999999999L);
                long lowestCopper = RequireLongValue(tuple[1], "lowest", 1, 999999999999L);
                long usualCopper = RequireLongValue(tuple[2], "usual", 1, 999999999999L);
                long units = RequireLongValue(tuple[3], "units", 0, 999999999999L);
                int days = (int)RequireLongValue(tuple[4], "days", 1, 365);

                items.Add(new MarketItemPrice
                {
                    ItemId = itemId,
                    MarketCopper = marketCopper,
                    LowestCopper = lowestCopper,
                    UsualCopper = usualCopper,
                    UnitsListed = units,
                    HistoryDays = days
                });
            }

            if (items.Count != declaredCount)
                throw new InvalidDataException("Item count mismatch: declared " + declaredCount + ", parsed " + items.Count);

            items.Sort((a, b) => a.ItemId.CompareTo(b.ItemId));

            return new MarketSnapshot
            {
                Version = version,
                Region = region,
                MarketSlug = market,
                HouseId = houseId,
                UpdatedUnix = updated,
                ItemCount = items.Count,
                Items = items
            };
        }

        private static object GetRequired(Dictionary<string, object> obj, string key)
        {
            object val;
            if (!obj.TryGetValue(key, out val))
                throw new InvalidDataException("Missing required field: " + key);
            return val;
        }

        private static Dictionary<string, object> RequireObject(object value, string context)
        {
            var dict = value as Dictionary<string, object>;
            if (dict == null)
                throw new InvalidDataException("Expected JSON object for " + context);
            return dict;
        }

        private static List<object> RequireArray(object value, string context)
        {
            var list = value as List<object>;
            if (list == null)
                throw new InvalidDataException("Expected JSON array for " + context);
            return list;
        }

        private static string RequireString(Dictionary<string, object> obj, string key)
        {
            var s = GetRequired(obj, key) as string;
            if (s == null)
                throw new InvalidDataException("Expected string for field: " + key);
            return s;
        }

        private static string RequireSafeText(Dictionary<string, object> obj, string key, int maxLen)
        {
            string s = RequireString(obj, key);
            if (s.Length == 0 || s.Length > maxLen)
                throw new InvalidDataException("Invalid text length for field: " + key);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x20 || c > 0x7E)
                    throw new InvalidDataException("Non-ASCII or control character in field: " + key);
            }
            return s;
        }

        private static long RequireInt64(Dictionary<string, object> obj, string key, long min, long max)
        {
            return RequireLongValue(GetRequired(obj, key), key, min, max);
        }

        private static long RequireLongValue(object value, string context, long min, long max)
        {
            if (!(value is long))
                throw new InvalidDataException("Expected integer for " + context);
            long num = (long)value;
            if (num < min || num > max)
                throw new InvalidDataException("Integer out of range for " + context + ": " + num);
            return num;
        }

        /// <summary>
        /// Strict JSON parser returning Dictionary&lt;string, object&gt;, List&lt;object&gt;,
        /// string, long (integers only), bool, or null. Rejects floating-point numbers and trailing junk.
        /// </summary>
        public static object Parse(string text)
        {
            if (string.IsNullOrEmpty(text))
                throw new InvalidDataException("JSON input is empty.");

            var parser = new Reader(text);
            object result = parser.ReadValue(0);
            parser.SkipWhitespace();
            if (!parser.End)
                throw new InvalidDataException("Unexpected trailing characters in JSON.");
            return result;
        }

        private sealed class Reader
        {
            private const int MaxDepth = 16;
            private readonly string _s;
            private int _pos;

            public Reader(string s)
            {
                _s = s;
                _pos = 0;
            }

            public bool End { get { return _pos >= _s.Length; } }

            public void SkipWhitespace()
            {
                while (_pos < _s.Length)
                {
                    char c = _s[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                        _pos++;
                    else
                        break;
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth)
                    throw new InvalidDataException("JSON nesting exceeds maximum allowed depth.");

                SkipWhitespace();
                if (End)
                    throw new InvalidDataException("Unexpected end of JSON.");

                char c = _s[_pos];
                if (c == '{') return ReadObject(depth + 1);
                if (c == '[') return ReadArray(depth + 1);
                if (c == '"') return ReadString();
                if (c == '-' || (c >= '0' && c <= '9')) return ReadInteger();
                if (MatchLiteral("true")) return true;
                if (MatchLiteral("false")) return false;
                if (MatchLiteral("null")) return null;

                throw new InvalidDataException("Unexpected character in JSON at offset " + _pos);
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                _pos++; // '{'
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!End && _s[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (End || _s[_pos] != '"')
                        throw new InvalidDataException("Expected string key in JSON object.");
                    string key = ReadString();
                    SkipWhitespace();
                    if (End || _s[_pos] != ':')
                        throw new InvalidDataException("Expected ':' after JSON key.");
                    _pos++;
                    object val = ReadValue(depth);
                    dict[key] = val;
                    SkipWhitespace();
                    if (End)
                        throw new InvalidDataException("Unterminated JSON object.");
                    char sep = _s[_pos];
                    if (sep == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (sep == '}')
                    {
                        _pos++;
                        return dict;
                    }
                    throw new InvalidDataException("Expected ',' or '}' in JSON object.");
                }
            }

            private List<object> ReadArray(int depth)
            {
                _pos++; // '['
                var list = new List<object>();
                SkipWhitespace();
                if (!End && _s[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (true)
                {
                    list.Add(ReadValue(depth));
                    SkipWhitespace();
                    if (End)
                        throw new InvalidDataException("Unterminated JSON array.");
                    char sep = _s[_pos];
                    if (sep == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (sep == ']')
                    {
                        _pos++;
                        return list;
                    }
                    throw new InvalidDataException("Expected ',' or ']' in JSON array.");
                }
            }

            private string ReadString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (!End)
                {
                    char c = _s[_pos++];
                    if (c == '"')
                        return sb.ToString();
                    if (c < 0x20)
                        throw new InvalidDataException("Unescaped control character in JSON string.");
                    if (c == '\\')
                    {
                        if (End)
                            throw new InvalidDataException("Unterminated escape in JSON string.");
                        char esc = _s[_pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 > _s.Length)
                                    throw new InvalidDataException("Incomplete \\u escape in JSON string.");
                                string hex = _s.Substring(_pos, 4);
                                int code;
                                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    throw new InvalidDataException("Invalid \\u escape in JSON string.");
                                sb.Append((char)code);
                                _pos += 4;
                                break;
                            default:
                                throw new InvalidDataException("Unsupported escape sequence in JSON string.");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new InvalidDataException("Unterminated JSON string.");
            }

            private long ReadInteger()
            {
                int start = _pos;
                if (_s[_pos] == '-')
                    _pos++;
                int digitsStart = _pos;
                while (!End && _s[_pos] >= '0' && _s[_pos] <= '9')
                    _pos++;
                if (_pos == digitsStart)
                    throw new InvalidDataException("Invalid integer token in JSON.");
                if (!End && (_s[_pos] == '.' || _s[_pos] == 'e' || _s[_pos] == 'E'))
                    throw new InvalidDataException("Floating-point numbers are rejected by strict integer schema.");

                string raw = _s.Substring(start, _pos - start);
                long value;
                if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                    throw new InvalidDataException("Integer overflow in JSON: " + raw);
                return value;
            }

            private bool MatchLiteral(string literal)
            {
                if (_pos + literal.Length > _s.Length)
                    return false;
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_s[_pos + i] != literal[i])
                        return false;
                }
                _pos += literal.Length;
                return true;
            }
        }
    }
}
