using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OpenAIRealtime.Json
{
    /// <summary>
    /// Minimal, dependency-free JSON model + parser/serializer. It deliberately
    /// mirrors the small slice of the Newtonsoft.Json.Linq API this project uses
    /// (JObject / JArray / JValue, indexers, implicit/explicit conversions, Parse,
    /// ToString) so the rest of the codebase stays unchanged if you later swap back
    /// to Newtonsoft — just change the `using`.
    ///
    /// Scope: enough for the Realtime protocol (objects, arrays, strings, numbers,
    /// booleans, null, standard escapes incl. \uXXXX). Not a general-purpose,
    /// spec-exhaustive implementation.
    /// </summary>
    public enum Formatting { None, Indented }

    public abstract class JToken
    {
        // ---- Indexers (overridden where meaningful) -------------------------
        public virtual JToken this[string key]
        {
            get => null;
            set => throw new NotSupportedException("Indexer not supported on this token type.");
        }

        public virtual JToken this[int index] => null;

        // ---- Conversions IN (primitive -> token) ----------------------------
        public static implicit operator JToken(string value) => JValue.From(value);
        public static implicit operator JToken(int value) => JValue.From(value);
        public static implicit operator JToken(long value) => JValue.From(value);
        public static implicit operator JToken(float value) => JValue.From(value);
        public static implicit operator JToken(double value) => JValue.From(value);
        public static implicit operator JToken(bool value) => JValue.From(value);

        // ---- Conversions OUT (token -> primitive) ---------------------------
        public static explicit operator string(JToken t) => t?.AsString();
        public static explicit operator float(JToken t) => t?.AsFloat() ?? 0f;
        public static explicit operator double(JToken t) => t?.AsDouble() ?? 0d;
        public static explicit operator int(JToken t) => t == null ? 0 : (int)t.AsDouble();
        public static explicit operator bool(JToken t) => t?.AsBool() ?? false;

        // ---- Value accessors (overridden by JValue) -------------------------
        protected virtual string AsString() => ToString();
        protected virtual float AsFloat() => 0f;
        protected virtual double AsDouble() => 0d;
        protected virtual bool AsBool() => false;

        // ---- Serialization --------------------------------------------------
        public override string ToString() => ToString(Formatting.None);

        public string ToString(Formatting formatting)
        {
            var sb = new StringBuilder();
            WriteTo(sb);
            return sb.ToString();
        }

        internal abstract void WriteTo(StringBuilder sb);

        // ---- Parsing --------------------------------------------------------
        public static JToken Parse(string json)
        {
            var parser = new JsonParser(json);
            var result = parser.ParseValue();
            parser.SkipWhitespace();
            return result;
        }

        internal static void WriteEscapedString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    public sealed class JObject : JToken
    {
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, JToken> _map = new Dictionary<string, JToken>();

        public int Count => _order.Count;

        public override JToken this[string key]
        {
            get => _map.TryGetValue(key, out var v) ? v : null;
            set
            {
                if (!_map.ContainsKey(key)) _order.Add(key);
                _map[key] = value ?? JValue.CreateNull();
            }
        }

        public bool ContainsKey(string key) => _map.ContainsKey(key);

        /// <summary>Property names in insertion order.</summary>
        public IReadOnlyList<string> Keys => _order;

        public bool Remove(string key) => _map.Remove(key) && _order.Remove(key);

        public new static JObject Parse(string json)
        {
            return JToken.Parse(json) as JObject
                   ?? throw new FormatException("JSON root is not an object.");
        }

        internal override void WriteTo(StringBuilder sb)
        {
            sb.Append('{');
            for (int i = 0; i < _order.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WriteEscapedString(sb, _order[i]);
                sb.Append(':');
                _map[_order[i]].WriteTo(sb);
            }
            sb.Append('}');
        }
    }

    public sealed class JArray : JToken, IEnumerable<JToken>
    {
        private readonly List<JToken> _items = new List<JToken>();

        public int Count => _items.Count;

        public override JToken this[int index] =>
            index >= 0 && index < _items.Count ? _items[index] : null;

        public void Add(JToken item) => _items.Add(item ?? JValue.CreateNull());

        public IEnumerator<JToken> GetEnumerator() => _items.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

        internal override void WriteTo(StringBuilder sb)
        {
            sb.Append('[');
            for (int i = 0; i < _items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                _items[i].WriteTo(sb);
            }
            sb.Append(']');
        }
    }

    public sealed class JValue : JToken
    {
        private enum Kind { Null, String, Number, Bool }

        private readonly Kind _kind;
        private readonly string _str;
        private readonly double _num;
        private readonly bool _bool;

        private JValue(Kind kind, string str = null, double num = 0, bool b = false)
        {
            _kind = kind; _str = str; _num = num; _bool = b;
        }

        public static JValue CreateNull() => new JValue(Kind.Null);
        public static JValue From(string v) => v == null ? CreateNull() : new JValue(Kind.String, str: v);
        public static JValue From(bool v) => new JValue(Kind.Bool, b: v);
        public static JValue From(double v) => new JValue(Kind.Number, num: v);
        public static JValue From(long v) => new JValue(Kind.Number, num: v);
        public static JValue From(int v) => new JValue(Kind.Number, num: v);

        // Round-trip through the float's shortest string so e.g. 0.8f serializes as
        // "0.8" rather than "0.800000011920929".
        public static JValue From(float v) =>
            new JValue(Kind.Number, num: double.Parse(v.ToString("R", CultureInfo.InvariantCulture),
                                                       CultureInfo.InvariantCulture));

        internal static JValue FromNumberLiteral(string literal) =>
            new JValue(Kind.Number, num: double.Parse(literal, CultureInfo.InvariantCulture));

        internal static JValue FromString(string s) => new JValue(Kind.String, str: s);
        internal static JValue Bool(bool b) => new JValue(Kind.Bool, b: b);
        internal static JValue Null() => new JValue(Kind.Null);

        public bool IsNull => _kind == Kind.Null;

        protected override string AsString() => _kind switch
        {
            Kind.String => _str,
            Kind.Number => _num.ToString("R", CultureInfo.InvariantCulture),
            Kind.Bool => _bool ? "true" : "false",
            _ => null,
        };

        protected override double AsDouble() => _kind switch
        {
            Kind.Number => _num,
            Kind.String => double.TryParse(_str, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0d,
            Kind.Bool => _bool ? 1d : 0d,
            _ => 0d,
        };

        protected override float AsFloat() => (float)AsDouble();

        protected override bool AsBool() => _kind switch
        {
            Kind.Bool => _bool,
            Kind.Number => _num != 0d,
            Kind.String => bool.TryParse(_str, out var b) && b,
            _ => false,
        };

        public override string ToString() => AsString();

        internal override void WriteTo(StringBuilder sb)
        {
            switch (_kind)
            {
                case Kind.Null: sb.Append("null"); break;
                case Kind.Bool: sb.Append(_bool ? "true" : "false"); break;
                case Kind.Number: sb.Append(_num.ToString("R", CultureInfo.InvariantCulture)); break;
                case Kind.String: WriteEscapedString(sb, _str); break;
            }
        }
    }

    /// <summary>Recursive-descent JSON parser.</summary>
    internal sealed class JsonParser
    {
        private readonly string _s;
        private int _i;

        public JsonParser(string s) { _s = s ?? ""; _i = 0; }

        public void SkipWhitespace()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        public JToken ParseValue()
        {
            SkipWhitespace();
            if (_i >= _s.Length) throw new FormatException("Unexpected end of JSON.");

            char c = _s[_i];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return JValue.FromString(ParseString());
                case 't': case 'f': return ParseBool();
                case 'n': Expect("null"); return JValue.Null();
                default: return ParseNumber();
            }
        }

        private JObject ParseObject()
        {
            var obj = new JObject();
            _i++; // {
            SkipWhitespace();
            if (Peek() == '}') { _i++; return obj; }

            while (true)
            {
                SkipWhitespace();
                string key = ParseString();
                SkipWhitespace();
                if (Peek() != ':') throw new FormatException($"Expected ':' at {_i}.");
                _i++;
                obj[key] = ParseValue();
                SkipWhitespace();
                char c = Peek();
                if (c == ',') { _i++; continue; }
                if (c == '}') { _i++; break; }
                throw new FormatException($"Expected ',' or '}}' at {_i}.");
            }
            return obj;
        }

        private JArray ParseArray()
        {
            var arr = new JArray();
            _i++; // [
            SkipWhitespace();
            if (Peek() == ']') { _i++; return arr; }

            while (true)
            {
                arr.Add(ParseValue());
                SkipWhitespace();
                char c = Peek();
                if (c == ',') { _i++; continue; }
                if (c == ']') { _i++; break; }
                throw new FormatException($"Expected ',' or ']' at {_i}.");
            }
            return arr;
        }

        private string ParseString()
        {
            if (Peek() != '"') throw new FormatException($"Expected '\"' at {_i}.");
            _i++;
            var sb = new StringBuilder();
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    char e = _s[_i++];
                    switch (e)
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
                            sb.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16));
                            _i += 4;
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            throw new FormatException("Unterminated string.");
        }

        private JValue ParseNumber()
        {
            int start = _i;
            while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
            return JValue.FromNumberLiteral(_s.Substring(start, _i - start));
        }

        private JValue ParseBool()
        {
            if (_s[_i] == 't') { Expect("true"); return JValue.Bool(true); }
            Expect("false"); return JValue.Bool(false);
        }

        private void Expect(string literal)
        {
            if (_i + literal.Length > _s.Length || _s.Substring(_i, literal.Length) != literal)
                throw new FormatException($"Expected '{literal}' at {_i}.");
            _i += literal.Length;
        }

        private char Peek() => _i < _s.Length ? _s[_i] : '\0';
    }
}
