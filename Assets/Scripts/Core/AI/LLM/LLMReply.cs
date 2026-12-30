// LlmReply.cs
// How FightingLLM turns a model's reply into moves.
//
//   * Chat models (llm.py get_move_from_response): every match of the regex "- ([\w ]+)", in order: the first is
//     played, the rest are queued. Not checked against the move list; a capture that is no move name ("STAND_A because
//     ...") types nothing, as in FightingLLM. Captures are trimmed (FightingLLM keeps trailing spaces).
//   * Local fine-tuned models (llm_local.py _extract_actions_from_response, one token of output): the reply without
//     line breaks, then the first that works of: exact name, upper-cased name, first upper-cased word that is a name,
//     the most similar name with difflib's SequenceMatcher ratio above 0.6; otherwise (and for an empty reply) DASH.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace DFIR.Core.AI.Llm
{
    public static class LlmReply
    {
        static readonly Regex MoveLine = new Regex(@"- ([\w ]+)", RegexOptions.CultureInvariant);

        /// <summary>Chat reply: the "- MOVE" captures in order (empty list when there are none).</summary>
        public static List<string> ParseChat(string reply)
        {
            var moves = new List<string>();
            if (string.IsNullOrEmpty(reply)) return moves;
            foreach (Match m in MoveLine.Matches(reply))
            {
                string move = m.Groups[1].Value.Trim();
                if (move.Length > 0) moves.Add(move);
            }
            return moves;
        }

        public const string LocalFallback = "DASH";

        /// <summary>Local model reply: exactly one move (DASH when nothing matches).</summary>
        public static string ParseLocal(string reply)
        {
            var actions = LlmActions.CommandableActions;
            if (string.IsNullOrEmpty(reply)) return LocalFallback;
            string r = reply.Replace("\n", "").Replace("\r", "").Trim();
            if (r.Length == 0) return LocalFallback;
            if (Array.IndexOf(actions, r) >= 0) return r;
            string upper = r.ToUpperInvariant();
            if (Array.IndexOf(actions, upper) >= 0) return upper;
            foreach (string word in upper.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (Array.IndexOf(actions, word) >= 0) return word;

            string best = null;
            long bestNum = 0, bestDen = 1;
            foreach (string a in actions)
            {
                // matches <= the shorter length: if even that can't beat 0.6, skip the O(n^2) match (long hallucinated replies)
                if (2L * Math.Min(upper.Length, a.Length) * 10 <= 6L * (upper.Length + a.Length)) continue;
                int matches = MatchingCharacters(upper, a), total = upper.Length + a.Length;
                // ratio = 2 * matches / total; keep the highest, first on ties.
                if (best == null || 2L * matches * bestDen > bestNum * total) { best = a; bestNum = 2L * matches; bestDen = total; }
            }
            return best != null && bestNum * 10 > 6 * bestDen ? best : LocalFallback;
        }

        /// <summary>difflib.SequenceMatcher(None, a, b) matching characters: longest common block, then both sides recursively.</summary>
        public static int MatchingCharacters(string a, string b) => Match(a, 0, a.Length, b, 0, b.Length);

        static int Match(string a, int alo, int ahi, string b, int blo, int bhi)
        {
            if (alo >= ahi || blo >= bhi) return 0;
            int bestI = alo, bestJ = blo, bestSize = 0;
            // Longest common substring; earliest in a, then earliest in b (difflib's tie-break).
            for (int i = alo; i < ahi; i++)
                for (int j = blo; j < bhi; j++)
                {
                    int k = 0;
                    while (i + k < ahi && j + k < bhi && a[i + k] == b[j + k]) k++;
                    if (k > bestSize) { bestI = i; bestJ = j; bestSize = k; }
                }
            if (bestSize == 0) return 0;
            return bestSize + Match(a, alo, bestI, b, blo, bestJ) + Match(a, bestI + bestSize, ahi, b, bestJ + bestSize, bhi);
        }
    }
}
