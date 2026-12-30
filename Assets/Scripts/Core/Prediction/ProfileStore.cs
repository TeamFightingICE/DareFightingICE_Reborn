// ProfileStore.cs


using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Text;
using DFIR.Core.Replay;
using DFIR.Core.Sim;

namespace DFIR.Core.Prediction
{
    public sealed class ProfileStore
    {
        public const int MinFrames = 600;
        public readonly string Directory;
        public ProfileStore(string directory)
        {
            Directory = directory ?? throw new ArgumentNullException(nameof(directory));
        }

        public static string CleanName(string name)
        {
            var sb = new StringBuilder();
            foreach (char ch in (name ?? "").Trim().ToUpperInvariant())
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_') sb.Append(ch);
                else if (ch == ' ' && sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
                if (sb.Length == 24) break;
            }
            return sb.ToString().Trim('_');
        }

        static string CharacterKey(int character) => Characters.IsValid(character) ? Characters.Get(character).Name.ToUpperInvariant() : "C" + character.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public string CharacterPath(int character) => Path.Combine(Directory, "characters", CharacterKey(character) + ".profile");

        public string PlayerPath(string name, int character)
        {
            string cleanName = CleanName(name);
            if (cleanName.Length == 0) throw new ArgumentException("Name cannot be empty after cleaning.", nameof(name));
            if (IsWindowsDeviceName(cleanName)) cleanName = "_" + cleanName;
            return Path.Combine(Directory, "players", cleanName + "." + CharacterKey(character) + ".profile");
        }

        static bool IsWindowsDeviceName(string name) => name == "CON" || name == "PRN" || name == "AUX" || name == "NUL" ||
                                        (name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) && name[3] >= '0' && name[3] <= '9');

        public InputProfile LoadPlayer(string name, int character) => CleanName(name).Length == 0 ? null : Load(PlayerPath(name, character));

        public InputProfile LoadCharacter(int character) => Load(CharacterPath(character));

        static InputProfile Load(string path)
        {
            try { return Read(path); }
            catch (Exception) { return null; }
        }

        static InputProfile Read(string path)
        {
            if (!File.Exists(path)) return null;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return null; }
            InputProfile profile;
            try { profile = InputProfile.FromBytes(bytes); }
            catch (Exception e) when (e is InvalidDataException || e is EndOfStreamException || e is FormatException || e is ArgumentException) { return null; }

            return profile.SituationScheme == Situation.Scheme ? profile : null;
        }

        public List<string> KnownPlayers()
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            string dir = Path.Combine(Directory, "players");
            try
            {
                if (System.IO.Directory.Exists(dir))
                {
                    foreach (var file in System.IO.Directory.GetFiles(dir, "*.profile"))
                    {
                        string name = Path.GetFileName(file);
                        int dot = name.IndexOf('.');
                        if (dot > 0) names.Add(name.Substring(0, dot).TrimStart('_'));
                    }
                }
            }
            catch (Exception) { }
            return new List<string>(names);
        }

        public bool AddMatch(string opponent, MatchSettings settings, ushort[] p1, ushort[] p2, int frames, int remotePlayer)
        {
            if (frames < MinFrames) return false;
            int character = remotePlayer == 0 ? settings.P1Character : settings.P2Character;
            var situations = Situations(settings, p1, p2, frames, remotePlayer);
            ushort[] inputs = remotePlayer == 0 ? p1 : p2;

            Update(CharacterPath(character), CharacterKey(character), inputs, situations, frames);
            if (CleanName(opponent).Length > 0)
                Update(PlayerPath(opponent, character), CleanName(opponent) + " / " + CharacterKey(character), inputs, situations, frames);
            return true;
        }

        public bool AddReplay(string opponent, ReplayData replay, int remotePlayer)
        {
            replay.GetAllInputs(out var p1, out var p2);
            return AddMatch(opponent, MatchSettings.FromBytes(replay.SettingsBytes), p1, p2, replay.FrameCount, remotePlayer);
        }

        void Update(string path, string label, ushort[] inputs, ushort[] situations, int frames)
        {
            var p = Read(path);

            if (p == null && File.Exists(path)) File.Copy(path, path + ".bak", true);
            p = p ?? new InputProfile();
            p.Label = label;
            p.AddStream(inputs, situations, frames);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path));
            AtomicFile.WriteAllBytes(path, p.ToBytes());
        }

        public static ushort[] Situations(MatchSettings settings, ushort[] p1, ushort[] p2, int frames, int player)
        {
            var g = FightGame.Create(settings);
            var s = new ushort[frames];
            for (int f = 0; f < frames; f++)
            {
                s[f] = (ushort)Situation.Of(g.State, player);
                g.Step(p1[f], p2[f]);
            }
            return s;
        }

    }

}
