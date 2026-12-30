// LlmSetup.cs
// Registers the LLM AI (FightingLLM port: DFIR.Core.AI.Llm.LlmAi with DFIR.Netcode.Llm.LlmHttpBackend) as "LLM" before
// the first scene, so it shows up among the CONTROL options on character select.
//
// Which model, first found wins:
//   command line   -llm <type:model>  [-llm-endpoint <url>]  [-llm-style <ZONING|RUSHDOWN|...>]
//   environment    DFIR_LLM_MODEL, DFIR_LLM_ENDPOINT, DFIR_LLM_STYLE
//   file           <persistentDataPath>/llm.txt with lines model=..., endpoint=..., style=...
//   default        ollama:mistral-nemo:12b (FightingLLM's default), style ZONING (FightingLLM's prompt)
// Every answer is written to the Unity log; a bad setting (e.g. openai without a key) leaves LLM out with a warning.

using System;
using System.Collections.Generic;
using System.IO;
using DFIR.Core.AI;
using DFIR.Core.AI.Llm;
using DFIR.Netcode.Llm;
using UnityEngine;

public static class LlmSetup
{
    public const string AiName = "LLM";

    /// <summary>The model in use (null when LLM is not offered) and why not.</summary>
    public static LlmHttpBackend Backend { get; private set; }
    public static string Style { get; private set; } = LlmPrompt.DefaultStyle;
    public static string Error { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Register()
    {
        // runs on every Play entry; with domain reload off the last run's model would otherwise stay registered
        Backend = null;
        Error = null;
        Style = LlmPrompt.DefaultStyle;
        AiRegistry.Unregister(AiName);

        var settings = ReadSettings();
        settings.TryGetValue("model", out string model);
        settings.TryGetValue("endpoint", out string endpoint);
        if (settings.TryGetValue("style", out string style) && !string.IsNullOrWhiteSpace(style)) Style = style.Trim().ToUpperInvariant();

        if (!LlmHttpBackend.TryCreate(model, endpoint, out var backend, out string error))
        {
            Error = error;
            Debug.LogWarning("[LLM] Not available: " + error);
            return;
        }
        Backend = backend;
        string aiStyle = Style;   // captured with backend: this registration's settings
        AiRegistry.Register(AiName, () =>
        {
            var ai = new LlmAi(backend, aiStyle, AiName);   // not the statics: a later Register may replace them
            ai.Answered = (prompt, reply, moves) =>
            {
                if (reply == null) Debug.LogWarning($"[LLM] {backend.Label} failed: {moves}");
                else Debug.Log($"[LLM] {backend.Label} -> {(moves.Length > 0 ? moves : "(no move)")}\n{reply}");
            };
            return ai;
        });
        Debug.Log($"[LLM] {backend.Label} at {backend.Endpoint}, style {Style}");
    }

    static Dictionary<string, string> ReadSettings()
    {
        var s = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Lowest priority first; later sources overwrite.
        try
        {
            string path = Path.Combine(Application.persistentDataPath, "llm.txt");
            if (File.Exists(path))
                foreach (string line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && !line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                        s[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
        }
        catch (Exception e) { Debug.LogWarning("[LLM] Could not read llm.txt: " + e.Message); }

        Env(s, "model", "DFIR_LLM_MODEL");
        Env(s, "endpoint", "DFIR_LLM_ENDPOINT");
        Env(s, "style", "DFIR_LLM_STYLE");

        string[] args;
        try { args = Environment.GetCommandLineArgs(); } catch { args = Array.Empty<string>(); }
        for (int i = 0; i < args.Length; i++)
        {
            string key = string.Equals(args[i], "-llm", StringComparison.OrdinalIgnoreCase) ? "model"
                       : string.Equals(args[i], "-llm-endpoint", StringComparison.OrdinalIgnoreCase) ? "endpoint"
                       : string.Equals(args[i], "-llm-style", StringComparison.OrdinalIgnoreCase) ? "style" : null;
            if (key == null) continue;
            // "-llm -llm-style X": the next flag is not a value; it is read on its own turn.
            if (i + 1 >= args.Length || args[i + 1].StartsWith("-", StringComparison.Ordinal))
            {
                Debug.LogWarning("[LLM] " + args[i] + " needs a value; ignored");
                continue;
            }
            s[key] = args[++i];   // skip the value: it is never read as a flag
        }
        return s;
    }

    static void Env(Dictionary<string, string> s, string key, string variable)
    {
        string v = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(v)) s[key] = v;
    }
}
