// LlmActions.cs
// The move names of TeamFightingICE/FightingLLM and how each one is typed in this engine.
//
// FightingLLM's agent (ai/agent.py) picks its random opening move from a fixed tuple of 40 DareFightingICE action
// names (AgentActions, same order). A reply is turned into keys by DFI's CommandCenter; here by DfiCommandCenter with
// the key strings of DfiActions. Names DfiActions leaves out because this engine has no such motion get DFI's own key
// strings, so they do what those keys do here: DASH "6 5 6" and BACK_STEP "4 5 4" walk, AIR_GUARD "7" does nothing
// useful in the air, CROUCH "2" crouches, NEUTRAL "5" lets go. An unknown name types nothing, like DFI.

using System;
using System.Collections.Generic;

namespace DFIR.Core.AI.Llm
{
    public static class LlmActions
    {
        /// <summary>FightingLLM's agent.py action tuple (40 names, its order): the random first move of a round.</summary>
        public static readonly string[] AgentActions =
        {
            "AIR_A", "AIR_B", "AIR_D_DB_BA", "AIR_D_DB_BB", "AIR_D_DF_FA", "AIR_D_DF_FB", "AIR_DA", "AIR_DB",
            "AIR_F_D_DFA", "AIR_F_D_DFB", "AIR_FA", "AIR_FB", "AIR_UA", "AIR_UB", "BACK_JUMP", "BACK_STEP",
            "CROUCH_A", "CROUCH_B", "CROUCH_FA", "CROUCH_FB", "CROUCH_GUARD", "DASH", "FOR_JUMP", "FORWARD_WALK",
            "JUMP", "NEUTRAL", "STAND_A", "STAND_B", "STAND_D_DB_BA", "STAND_D_DB_BB", "STAND_D_DF_FA", "STAND_D_DF_FB",
            "STAND_D_DF_FC", "STAND_F_D_DFA", "STAND_F_D_DFB", "STAND_FA", "STAND_FB", "STAND_GUARD", "THROW_A", "THROW_B",
        };

        /// <summary>FightingLLM's llm_local.py COMMANDABLE_ACTIONS: what a reply of a local (fine-tuned) model is matched against.</summary>
        public static readonly string[] CommandableActions =
        {
            "FORWARD_WALK", "DASH", "BACK_STEP", "CROUCH", "JUMP", "FOR_JUMP", "BACK_JUMP", "STAND_GUARD", "CROUCH_GUARD",
            "AIR_GUARD", "STAND_A", "STAND_B", "THROW_A", "THROW_B", "CROUCH_A", "CROUCH_B", "STAND_FA", "STAND_FB",
            "CROUCH_FA", "CROUCH_FB", "STAND_F_D_DFA", "STAND_F_D_DFB", "STAND_D_DB_BA", "STAND_D_DB_BB", "STAND_D_DF_FA",
            "STAND_D_DF_FB", "STAND_D_DF_FC", "AIR_A", "AIR_B", "AIR_DA", "AIR_DB", "AIR_FA", "AIR_FB", "AIR_UA", "AIR_UB",
            "AIR_F_D_DFA", "AIR_F_D_DFB", "AIR_D_DB_BA", "AIR_D_DB_BB", "AIR_D_DF_FA", "AIR_D_DF_FB",
        };

        static readonly Dictionary<string, DfiAction> byName = Build();

        static Dictionary<string, DfiAction> Build()
        {
            var d = new Dictionary<string, DfiAction>(StringComparer.Ordinal);
            d[DfiActions.Super.Name] = DfiActions.Super;
            foreach (var a in DfiActions.Ground) d[a.Name] = a;
            foreach (var a in DfiActions.Air) d[a.Name] = a;
            // DFI CommandCenter key strings for names this engine has no motion for.
            Add(d, "DASH", "6 5 6", false);
            Add(d, "BACK_STEP", "4 5 4", false);
            Add(d, "CROUCH", "2", false);
            Add(d, "NEUTRAL", "5", false);
            Add(d, "AIR_GUARD", "7", true);
            return d;
        }

        static void Add(Dictionary<string, DfiAction> d, string name, string keys, bool air) =>
            d[name] = new DfiAction(name, keys, air, DfiActionType.Movement);

        /// <summary>The action to type for a name, or null (unknown names type nothing, as in DFI). Exact, case-sensitive.</summary>
        public static DfiAction Find(string name) =>
            name != null && byName.TryGetValue(name, out var a) ? a : null;
    }
}
