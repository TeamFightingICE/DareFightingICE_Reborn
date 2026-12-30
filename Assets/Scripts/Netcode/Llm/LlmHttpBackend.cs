// LlmHttpBackend.cs
// The model connection of the LLM AI (DFIR.Core.AI.Llm.LlmAi): FightingLLM's model choices over an OpenAI-compatible
// HTTP API.
//
// The model is named like FightingLLM's --llm_model, "<type>:<model>":
//   ollama:mistral-nemo:12b    Ollama on http://localhost:11434/v1 (FightingLLM's default model)
//   lmstudio:<model>           LM Studio on http://localhost:1234/v1
//   openai:<model>             api.openai.com, key from the environment variable openai_api_key (FightingLLM's
//                              name) or OPENAI_API_KEY
//   local:<model path>         a local fine-tuned model. FightingLLM loads it in-process with vLLM; here it is served
//                              by `vllm serve <model path>` (http://localhost:8000/v1), which names the model after
//                              its path, so the same "local:<path>" works. The FightingLLM fine-tunes are e.g.
//                              anonymous2120/llm-fighting-rushdown and anonymous2120/llm-fighting-zoning.
// Chat models get one user message and FightingLLM's call (no temperature, no token limit): /chat/completions.
// Local models get llm_local.py's sampling: one token, temperature 0.2, top_p 0.9, top_k 10, repetition penalty 1.2,
// special tokens kept: /completions (vLLM accepts top_k and repetition_penalty there).
// Any type can be pointed elsewhere with an endpoint (e.g. a vLLM or Ollama server on another PC).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DFIR.Core.AI.Llm;

namespace DFIR.Netcode.Llm
{
    public sealed class LlmHttpBackend : ILlmBackend
    {
        public const string DefaultModel = "ollama:mistral-nemo:12b";

        // llm_local.py sampling for local models.
        public const int LocalMaxTokens = 1;
        public const double LocalTemperature = 0.2, LocalTopP = 0.9, LocalRepetitionPenalty = 1.2;
        public const int LocalTopK = 10;

        public const int MaxResponseBytes = 1 << 20;   // a reply is one short completion; more is a broken / hostile server

        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        public string Type { get; }
        public string Model { get; }
        public string Endpoint { get; }
        readonly string apiKey;

        public string Label => (Type + ":" + Model).ToUpperInvariant();
        public bool LocalFormat => Type == "local";

        LlmHttpBackend(string type, string model, string endpoint, string apiKey)
        {
            Type = type; Model = model; Endpoint = endpoint.TrimEnd('/'); this.apiKey = apiKey;
        }

        /// <summary>
        /// "type:model" as FightingLLM's --llm_model. endpoint overrides the type's default URL (…/v1). Returns false
        /// with a reason for an unknown type, a missing model or a missing OpenAI key.
        /// </summary>
        public static bool TryCreate(string spec, string endpoint, out LlmHttpBackend backend, out string error,
                                     Func<string, string> environment = null)
        {
            backend = null;
            error = null;
            environment ??= Environment.GetEnvironmentVariable;
            spec = string.IsNullOrWhiteSpace(spec) ? DefaultModel : spec.Trim();
            int colon = spec.IndexOf(':');
            if (colon <= 0 || colon == spec.Length - 1) { error = "MODEL MUST BE <type>:<model>, e.g. " + DefaultModel; return false; }
            string type = spec.Substring(0, colon).ToLowerInvariant(), model = spec.Substring(colon + 1);
            string url, key;
            switch (type)
            {
                case "ollama": url = "http://localhost:11434/v1"; key = "ollama"; break;
                case "lmstudio": url = "http://localhost:1234/v1"; key = "lmstudio"; break;
                case "local": url = "http://localhost:8000/v1"; key = "local"; break;
                case "openai":
                    url = "https://api.openai.com/v1";
                    key = environment("openai_api_key");
                    if (string.IsNullOrWhiteSpace(key)) key = environment("OPENAI_API_KEY");
                    if (string.IsNullOrWhiteSpace(key)) { error = "OPENAI NEEDS THE ENVIRONMENT VARIABLE openai_api_key"; return false; }
                    break;
                default: error = "UNKNOWN MODEL TYPE '" + type + "' (local, ollama, lmstudio or openai)"; return false;
            }
            if (!string.IsNullOrWhiteSpace(endpoint)) url = endpoint.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            { error = "THE ENDPOINT MUST BE AN http:// OR https:// URL"; return false; }
            if (type == "openai" && uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
            { error = "OPENAI ENDPOINTS MUST USE https:// (THE API KEY WOULD BE SENT IN THE CLEAR)"; return false; }
            key = key.Trim();
            foreach (char ch in key)
                if (ch < 0x21 || ch > 0x7E) { error = "THE API KEY CONTAINS INVALID CHARACTERS"; return false; }
            backend = new LlmHttpBackend(type, model, url, key);
            return true;
        }

        public async Task<string> Ask(string prompt, CancellationToken cancel)
        {
            string path = LocalFormat ? "/completions" : "/chat/completions";
            using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint + path))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                request.Content = new StringContent(RequestBody(prompt), Encoding.UTF8, "application/json");
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
                {
                    string body;
                    try { body = await ReadCapped(response, cancel).ConfigureAwait(false); }
                    catch (Exception) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }   // the abort disposed the response
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase}: {Shorten(body)}");
                    return ParseResponse(body, LocalFormat);
                }
            }
        }

        /// <summary>The body as UTF-8, at most MaxResponseBytes; cancel aborts the read even where the stream ignores tokens (Mono).</summary>
        static async Task<string> ReadCapped(HttpResponseMessage response, CancellationToken cancel)
        {
            using (cancel.Register(response.Dispose))
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var mem = new MemoryStream())
            {
                var chunk = new byte[8192];
                int n;
                while ((n = await stream.ReadAsync(chunk, 0, chunk.Length, cancel).ConfigureAwait(false)) > 0)
                {
                    if (mem.Length + n > MaxResponseBytes) throw new InvalidOperationException("reply larger than " + MaxResponseBytes + " bytes");
                    mem.Write(chunk, 0, n);
                }
                cancel.ThrowIfCancellationRequested();
                return Encoding.UTF8.GetString(mem.GetBuffer(), 0, (int)mem.Length);
            }
        }

        static string Shorten(string s) => s == null ? "" : s.Length <= 200 ? s : s.Substring(0, 200) + "...";

        /// <summary>The JSON request body for a prompt.</summary>
        public string RequestBody(string prompt)
        {
            if (prompt == null) throw new ArgumentNullException(nameof(prompt));
            var sb = new StringBuilder(prompt.Length + 256);
            sb.Append("{\"model\":").Append(Json.Quote(Model));
            if (LocalFormat)
            {
                sb.Append(",\"prompt\":").Append(Json.Quote(prompt))
                  .Append(",\"max_tokens\":").Append(LocalMaxTokens)
                  .Append(",\"temperature\":").Append(LocalTemperature.ToString(CultureInfo.InvariantCulture))
                  .Append(",\"top_p\":").Append(LocalTopP.ToString(CultureInfo.InvariantCulture))
                  .Append(",\"top_k\":").Append(LocalTopK)
                  .Append(",\"repetition_penalty\":").Append(LocalRepetitionPenalty.ToString(CultureInfo.InvariantCulture))
                  .Append(",\"skip_special_tokens\":false,\"spaces_between_special_tokens\":false");
            }
            else
            {
                sb.Append(",\"messages\":[{\"role\":\"user\",\"content\":").Append(Json.Quote(prompt)).Append("}]");
            }
            return sb.Append('}').ToString();
        }

        /// <summary>choices[0].message.content (chat) or choices[0].text (completions).</summary>
        public static string ParseResponse(string body, bool completions)
        {
            var root = Json.Parse(body) as Dictionary<string, object>;
            if (root == null) throw new FormatException("reply is not a JSON object");
            if (!(root.TryGetValue("choices", out var c) && c is List<object> choices && choices.Count > 0 && choices[0] is Dictionary<string, object> first))
                throw new FormatException("reply has no choices: " + Shorten(body));
            if (completions) return first.TryGetValue("text", out var t) ? t as string ?? "" : "";
            if (first.TryGetValue("message", out var m) && m is Dictionary<string, object> message &&
                message.TryGetValue("content", out var content)) return content as string ?? "";
            return "";
        }
    }

    /// <summary>Just enough JSON for the OpenAI API: string quoting and a reader (objects, arrays, strings, numbers, literals).</summary>
    public static class Json
    {
        public static string Quote(string s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            var sb = new StringBuilder(s.Length + 16).Append('"');
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static object Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            int i = 0;
            object v = Value(text, ref i, 0);
            Skip(text, ref i);
            if (i != text.Length) throw new FormatException("trailing characters in JSON");
            return v;
        }

        static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        /// <summary>Deeper nesting is refused: recursion that deep would overflow the stack, which kills the process.</summary>
        const int MaxDepth = 64;

        static object Value(string s, ref int i, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("JSON nested too deeply");
            Skip(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end of JSON");
            char c = s[i];
            if (c == '{')
            {
                var o = new Dictionary<string, object>();
                i++; Skip(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return o; }
                while (true)
                {
                    Skip(s, ref i);
                    string key = String(s, ref i);
                    Skip(s, ref i);
                    Expect(s, ref i, ':');
                    o[key] = Value(s, ref i, depth + 1);
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, '}');
                    return o;
                }
            }
            if (c == '[')
            {
                var a = new List<object>();
                i++; Skip(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return a; }
                while (true)
                {
                    a.Add(Value(s, ref i, depth + 1));
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    Expect(s, ref i, ']');
                    return a;
                }
            }
            if (c == '"') return String(s, ref i);
            if (Word(s, ref i, "true")) return true;
            if (Word(s, ref i, "false")) return false;
            if (Word(s, ref i, "null")) return null;
            return Number(s, ref i);
        }

        // RFC 8259: -?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?
        static double Number(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && s[i] == '-') i++;
            if (i < s.Length && s[i] == '0') i++;
            else if (Digits(s, ref i) == 0) throw new FormatException("bad JSON value at " + start);
            if (i < s.Length && s[i] == '.')
            {
                i++;
                if (Digits(s, ref i) == 0) throw new FormatException("bad JSON number at " + start);
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                if (Digits(s, ref i) == 0) throw new FormatException("bad JSON number at " + start);
            }
            double v;
            try { v = double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture); }
            catch (OverflowException) { v = double.PositiveInfinity; }   // Mono throws, .NET Core returns Infinity
            if (double.IsInfinity(v)) throw new FormatException("JSON number out of range at " + start);
            return v;
        }

        static int Digits(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            return i - start;
        }

        static int Hex(char c) =>
            c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 :
            throw new FormatException("bad JSON \\u escape");

        static bool Word(string s, ref int i, string w)
        {
            if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
            i += w.Length;
            return true;
        }

        static void Expect(string s, ref int i, char c)
        {
            if (i >= s.Length || s[i] != c) throw new FormatException($"expected '{c}' in JSON at {i}");
            i++;
        }

        static string String(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("unterminated JSON string");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c < 0x20) throw new FormatException("unescaped control character in JSON string");
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) throw new FormatException("bad JSON escape");
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("bad JSON \\u escape");
                        sb.Append((char)(Hex(s[i]) << 12 | Hex(s[i + 1]) << 8 | Hex(s[i + 2]) << 4 | Hex(s[i + 3])));
                        i += 4;
                        break;
                    case '"': case '\\': case '/': sb.Append(e); break;
                    default: throw new FormatException("bad JSON escape \\" + e);
                }
            }
        }
    }
}
