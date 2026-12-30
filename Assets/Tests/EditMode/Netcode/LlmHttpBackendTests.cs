// LlmHttpBackendTests.cs
// The LLM AI's model connection: FightingLLM's "<type>:<model>" names and default servers, the request bodies (chat
// for ollama / lmstudio / openai, completions with llm_local.py's sampling for local models), reading the replies,
// and the small JSON reader. No network.

using System.Collections.Generic;
using DFIR.Netcode.Llm;
using NUnit.Framework;

namespace DFIR.Tests
{
    public class LlmHttpBackendTests
    {
        static string NoEnv(string name) => null;

        static LlmHttpBackend Make(string spec, string endpoint = null, System.Func<string, string> env = null)
        {
            Assert.IsTrue(LlmHttpBackend.TryCreate(spec, endpoint, out var b, out string error, env ?? NoEnv), error);
            return b;
        }

        [Test]
        public void Spec_DefaultsLikeFightingLlm()
        {
            var b = Make(null);
            Assert.AreEqual("ollama", b.Type);
            Assert.AreEqual("mistral-nemo:12b", b.Model, "only the first colon splits");
            Assert.AreEqual("http://localhost:11434/v1", b.Endpoint);
            Assert.IsFalse(b.LocalFormat);
            Assert.AreEqual("http://localhost:1234/v1", Make("lmstudio:qwen").Endpoint);
            var local = Make("local:anonymous2120/llm-fighting-zoning");
            Assert.IsTrue(local.LocalFormat);
            Assert.AreEqual("anonymous2120/llm-fighting-zoning", local.Model);
            Assert.AreEqual("http://localhost:8000/v1", local.Endpoint);
            Assert.AreEqual("http://gpu-box:9000/v1", Make("local:m", "http://gpu-box:9000/v1/").Endpoint);
        }

        [Test]
        public void Spec_Errors()
        {
            Assert.IsFalse(LlmHttpBackend.TryCreate("openai:gpt-4o", null, out _, out string e1, NoEnv));
            StringAssert.Contains("openai_api_key", e1);
            Assert.IsTrue(LlmHttpBackend.TryCreate("openai:gpt-4o", null, out _, out _, n => n == "openai_api_key" ? "k" : null));
            Assert.IsFalse(LlmHttpBackend.TryCreate("openai:gpt-4o", null, out _, out _, n => n == "openai_api_key" ? "   " : null),
                           "a blank key would send an empty Bearer header");
            Assert.IsFalse(LlmHttpBackend.TryCreate("gemini:x", null, out _, out _, NoEnv));
            Assert.IsFalse(LlmHttpBackend.TryCreate("ollama:", null, out _, out _, NoEnv));
            Assert.IsFalse(LlmHttpBackend.TryCreate("nomodel", null, out _, out _, NoEnv));
            System.Func<string, string> key = n => n == "openai_api_key" ? "k" : null;
            Assert.IsFalse(LlmHttpBackend.TryCreate("ollama:m", "ftp://pc/v1", out _, out _, NoEnv));
            Assert.IsFalse(LlmHttpBackend.TryCreate("ollama:m", "not a url", out _, out _, NoEnv));
            Assert.IsFalse(LlmHttpBackend.TryCreate("openai:gpt-4o", "http://proxy.example/v1", out _, out _, key), "key over plain http");
            Assert.IsTrue(LlmHttpBackend.TryCreate("openai:gpt-4o", "http://localhost:4000/v1", out _, out _, key));
            Assert.IsFalse(LlmHttpBackend.TryCreate("openai:gpt-4o", null, out _, out _, n => n == "openai_api_key" ? "k\r\nX-Evil: 1" : null));
        }

        [Test]
        public void ChatRequest_OneUserMessage_NoSamplingSettings()
        {
            string body = Make("ollama:mistral-nemo:12b").RequestBody("line \"1\"\nline 2");
            StringAssert.StartsWith("{\"model\":\"mistral-nemo:12b\",\"messages\":[{\"role\":\"user\",\"content\":", body);
            StringAssert.Contains("\\n", body, "newline escaped");
            StringAssert.DoesNotContain("\n", body);
            var parsed = (Dictionary<string, object>)Json.Parse(body);
            var msg = (Dictionary<string, object>)((List<object>)parsed["messages"])[0];
            Assert.AreEqual("line \"1\"\nline 2", msg["content"]);
        }

        [Test]
        public void LocalRequest_UsesLlmLocalSampling()
        {
            var parsed = (Dictionary<string, object>)Json.Parse(Make("local:m").RequestBody("P"));
            Assert.AreEqual("P", parsed["prompt"]);
            Assert.AreEqual(1.0, parsed["max_tokens"]);
            Assert.AreEqual(0.2, parsed["temperature"]);
            Assert.AreEqual(0.9, parsed["top_p"]);
            Assert.AreEqual(10.0, parsed["top_k"]);
            Assert.AreEqual(1.2, parsed["repetition_penalty"]);
            Assert.AreEqual(false, parsed["skip_special_tokens"]);
        }

        [Test]
        public void Responses_AreRead()
        {
            Assert.AreEqual("- STAND_A\nbecause",
                LlmHttpBackend.ParseResponse("{\"id\":\"x\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"- STAND_A\\nbecause\"}}],\"usage\":{\"total_tokens\":12}}", false));
            Assert.AreEqual("JUMP", LlmHttpBackend.ParseResponse("{\"choices\":[{\"text\":\"JUMP\",\"logprobs\":null}]}", true));
            Assert.AreEqual("\u00e9", LlmHttpBackend.ParseResponse("{\"choices\":[{\"text\":\"\u00e9\"}]}", true));
            Assert.Throws<System.FormatException>(() => LlmHttpBackend.ParseResponse("{\"error\":\"model not found\"}", false));
        }

        /// <summary>A reply nested absurdly deep is refused instead of overflowing the stack (which would kill the game).</summary>
        [Test]
        public void DeeplyNestedJson_IsRefused_NotAStackOverflow()
        {
            Assert.Throws<System.FormatException>(() => Json.Parse(new string('[', 100000)));
            string ok = new string('[', 60) + new string(']', 60);
            Assert.IsInstanceOf<System.Collections.Generic.List<object>>(Json.Parse(ok), "normal nesting still parses");
        }

        /// <summary>M-NET-7: the reader follows RFC 8259 and fails with FormatException / ArgumentNullException only.</summary>
        [Test]
        public void JsonIsStrict()
        {
            Assert.Throws<System.ArgumentNullException>(() => Json.Parse(null));
            Assert.Throws<System.ArgumentNullException>(() => Json.Quote(null));
            Assert.Throws<System.ArgumentNullException>(() => Make("ollama:m").RequestBody(null));
            foreach (string bad in new[] { "\"\\u 041\"", "\"\\a\"", "\"a\u0001b\"", "1e999", "-1e999", "+1", ".5", "1.", "01", "-", "1e" })
                Assert.Throws<System.FormatException>(() => Json.Parse(bad), bad);
            Assert.AreEqual("A/\"\\", Json.Parse("\"\\u0041\\/\\\"\\\\\""));
            Assert.AreEqual(-0.5e2, Json.Parse("-0.5E+2"));
            Assert.AreEqual(0.0, Json.Parse("0"));
            Assert.AreEqual("a\u0001b", Json.Parse(Json.Quote("a\u0001b")), "Quote escapes what Parse refuses raw");
        }
    }
}
