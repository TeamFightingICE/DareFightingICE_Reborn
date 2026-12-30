// RLPolicyLoader.cs

using DFIR.Core.AI;
using DFIR.Core.AI.Rl;
using UnityEngine;

public static class RlPolicyLoader
{
    public const string ResourcePath = "AI/rl_policy";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Load()
    {
        AiRegistry.Unregister("RL");
        var asset = Resources.Load<TextAsset>(ResourcePath);
        if (asset == null) return;
        if (!RlPolicy.TryLoadDefault(asset.bytes, out string error))
            Debug.LogWarning("RL AI not available: " + error);
        Resources.UnloadAsset(asset);
    }
}
