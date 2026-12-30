// AiRegistry.cs


using System;
using System.Collections.Generic;

namespace DFIR.Core.AI
{
    public static class AiRegistry
    {
        static readonly List<string> names = new List<string>();
        static readonly List<Func<IFighterAI>> factories = new List<Func<IFighterAI>>();

        static AiRegistry()
        {
            Register("CPU", () => new CpuAi());
            Register("RANDOM", () => new RandomAi());
            Register("MCTS", () => new MctsAi());
            Register("MCTS200", () => new MctsAi(200));
            Register("FUNDAMENTALS", () => new FundamentalsAi());
        }

        public static IReadOnlyList<string> Names => names;

        public static void Register(string name, Func<IFighterAI> factory)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Name cannot be null or empty.", nameof(name));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            string key = name.ToUpperInvariant();
            int i = names.IndexOf(key);
            if (i >= 0) factories[i] = factory;
            else { names.Add(key); factories.Add(factory); }
        }

        public static bool Unregister(string name)
        {
            int i = name == null ? -1 : names.IndexOf(name.ToUpperInvariant());
            if (i < 0) return false;
            names.RemoveAt(i);
            factories.RemoveAt(i);
            return true;
        }

        public static bool Contains(string name) => name != null && names.IndexOf(name.ToUpperInvariant()) >= 0;

        public static IFighterAI Create(string name)
        {
            if (name == null) return null;
            int i = names.IndexOf(name.ToUpperInvariant());
            return i >= 0 ? factories[i]() : null;
        }
    }
}